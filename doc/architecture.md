# Architecture

How Nexus works inside, and why. For people who change it. How to use the APIs
is in [Client API](client-api.md) and [Admin API](admin-api.md).

- [Folders of the server](#folders-of-the-server) and its [entrances](#entrances)
- [Signing in](#signing-in) and [administrators](#administrators)
- [Calls](#calls), [history](#history), [meetings](#meetings) and [events](#events)
- [Web client](#web-client) and [Nexus Admin](#nexus-admin)
- [One server per database](#one-server-per-database) and [changing data](#changing-data)
- [Container](#container) and [logs, traces and metrics](#logs-traces-and-metrics)

Meety Nexus is one server with one PostgreSQL database and a client in the
browser.

```mermaid
flowchart LR
    W[Web client] --> N[Nexus server] --> D[(PostgreSQL)]
    A[Nexus Admin] --> N
    N -- asks for a meeting --> M[Meety]
    W -. opens the link .-> M
```

## Folders of the server

The server is one project. Each folder has one concern, and a test checks
that it uses only what it may.

| Folder | Responsible for |
|---|---|
| `Accounts` | Users, devices, one-time codes, accounts made with invitations, e-mail addresses, pictures, search, personal directory, who sees whom connected, settings of users |
| `Calls` | States and rules of calls, deadlines |
| `Meetings` | Getting a meeting from Meety and letting the devices of a call in |
| `Mail` | Giving mails to the mail server |
| `Messaging` | Conversations, their members and messages, what each member may read and has read; files of messages, their checks and the sweep of the store |
| `Files` | Stores of bytes (a folder now), their marker of the installation, and setting objects aside |
| `Notifications` | Waking devices that do not listen, through providers such as Web Push |
| `Events` | Open event streams of the devices |
| `ClientApi` | Requests of communication clients, sign-in of devices |
| `Administration` | Administrators and their sessions, what they do with users, codes, invitations, devices and files, audit records, the state of the installation, help after an incident |
| `AdminApi` | Requests of operators, and the commands that send them |
| `Storage` | Tables, migrations, ownership of the database, changes, and the interface that is told about them |
| `Hosting` | Start, settings, entrances, errors, exit codes |
| `Diagnostics` | Health, version, logs, traces and metrics |

## Entrances

The server has separate entrances, each with its own kind of sign-in:

| Entrance | Serves | Who |
|---|---|---|
| Port for the client, 8090 | The web client, and the Client API `/api/v1` | Signed-in devices |
| Port for Nexus Admin, 8091 | Nexus Admin, and the Admin API `/admin/v1` | Signed-in administrators. Closed unless `Nexus:Admin:PublicBaseUrl` is set |
| Local socket | Admin API `/admin/v1`, and managing administrators | Whoever may open the socket: the server's own user |

Every connection is marked when it is accepted, and every endpoint says at
which entrance it exists and who may use it. An endpoint that does not say so
does not exist. Nothing in a request can change this, for example the host
name. At the port for the client, the administration looks like any unknown
address. The port for Nexus Admin does not have to be reachable from outside.

A test lists the endpoints that work without signing in: health, version,
signing in with a code, asking for a code by e-mail, checking and using an invitation, and signing in as an administrator.

## Signing in

There are no passwords. A user signs in a browser or program with a one-time
code and gets a random token, which is valid until the device is removed.

```mermaid
sequenceDiagram
    participant O as Operator
    participant N as Nexus
    participant D as Browser or program
    O->>N: code create alice
    N-->>O: One-time code
    O->>D: Passes on the code
    D->>N: Code and a name for the device
    N-->>D: Browser: cookie. Program: token
```

- The database holds only hashes of codes and tokens.
- A user has at most one unused code from an administrator or an own device. Codes from mails are [apart](#e-mail). Unknown, used, replaced and expired codes get the same answer.
- If two devices use a code at the same moment, the lock on the user lets one of them win.
- A browser gets the token in a cookie that pages cannot read and that is sent only to this address. A program sends it as `Authorization: Bearer`. If that header is present, the cookie does not count.
- A browser names the page that a request comes from (`Origin`). Changes are accepted only from Nexus' own address, so other pages cannot use somebody's sign-in. A request without `Origin` comes from a program and may not use the cookie.
- Attempts to sign in are limited per address, searches and new codes per user.

- **Invitations** are apart from codes, because they belong to no user yet: a row with the hash, the end, the address it was sent to and an administrator's note. Using one locks that row, makes the user and the device, and marks it used, in one change; of two people with one invitation the second finds it used. A taken login name changes nothing, so the invitation stays open. The row stays 30 days after its end, with the account it made, so administrators see what became of it.
- A program can choose its token and send it with the code. If the answer is lost, the same request finds the device by the hash of the token and gives the same answer. A browser cannot: its page must not know the token.

### E-mail

A user can have one address. It counts only when it is confirmed, by a code sent to it or by an administrator.

- **Codes from mails have a table of their own,** with a purpose. Anybody who knows an address can ask for a code to sign in. That must not replace the code that an administrator has given out, and a code to confirm an address must not sign in. For the same reason a new code to sign in does not end the earlier one: using one ends all.
- **Nobody learns who has an account.** The request for a code is put into a queue, and the answer is the same for every address. The work happens afterwards.
- **That an address is taken** is told only after the code has shown that the mailbox belongs to the person. The database keeps addresses unique, also if two confirm at the same moment.
- **An address that changes or goes** ends all open codes of the user and is told by a last mail.
- **Mails wait only in memory.** They carry codes that live for minutes; after a restart the person asks again, and no code is ever stored in readable form. Each mail is tried up to four times while it is still of use. Four at once, so a slow mail server does not hold up the others, and nobody waits for it.

### Pictures

The client cuts a picture to 256 x 256 and encodes it. The server decodes nothing: it accepts small PNG and JPEG files, judged by their first bytes, and reads the size in points, because a small file can be huge in memory. It gives them out only as that type. The version of a picture is part of its address, so browsers may keep the file.

Gravatar is asked by the server, with the hash of the own confirmed address, and only for the user who has pressed the button. The client then sends the picture like any other.

### Who is connected

People see each other connected if both have the other one in their directory, and the one who is seen does not hide. Hidden, away and not mutual look the same, also in the events.

- **Only in memory.** Every second the server compares the users with an open stream with those it has told about. So many changes become one, and nothing has to be reported by the streams.
- **Going is told after 10 seconds** without a stream. A reload or a short trouble of the network is no news.
- **The event says only "ask again".** Who may see whom is decided in one query when the client asks, so it is always the state of now.
- **Calls do not depend on it.** Whoever is not shown can still be called.

### Own devices

A user sees the devices in which they are signed in, adds another one, and
signs any of them out, also the present one ([requests](client-api.md#account-and-devices)).

- **Removed means out at once.** The change deletes the device and the unused codes to sign in of the user while the user is locked. Every other change checks the device again under the same lock. So whatever a removed device was doing has either happened completely before, or is refused. Then its streams are closed, also one that opens at the same moment.
- **A removed device cannot come back** with a code that it created before. Devices that were added earlier stay; the user checks the list.
- **A call goes on** if its device is removed. That device gets no link to the meeting any more. The user can hang up with another device; otherwise the call ends with its meeting, or at its deadline.
- **The link `/#code=…`** only fills in the code. It is used when the person presses "Sign in". The part after `#` is not sent to servers.
- **The last contact** is written at most once an hour for each device, so it can be a little older than the truth. An open stream counts as contact.

**Unused devices** stay until somebody removes them. An operator can set a
number of days (`Nexus:Devices:RemoveAfterUnusedDays`). Then devices without
contact for so long are signed out, but never one with an open stream, and
none in the first 24 hours after a start: otherwise a long outage or an old
backup would sign out everybody.

### Personal directory and settings

Each user keeps a list of people to find them again quickly. Nobody else can
see it, and being in it gives no rights: everybody can search for everybody.
Somebody who was disabled stays in the list with `canCall: false`; somebody who
was deleted disappears.

Settings are pairs of a key and a text. The server stores them without knowing
what they mean, so a client can add its own ones
([rules](client-api.md#settings-of-a-user)).

### Administration

The operator creates, renames, disables, enables and deletes users, creates
and withdraws codes, and removes devices. These changes follow the same rules
as those of the users:

- **Disabling** ends the present call as if the user had cancelled, declined or hung up, signs out all devices and withdraws the unused code, in one change. Nobody finds the user any more. Enabling brings back neither devices nor code.
- **Deleting** does the same and then removes everything personal: name, login name, e-mail, picture, devices, codes, directory, settings, uploads not sent. The row stays with `removed_at`, and a query filter hides it from every query that does not ask for it, so nobody finds, lists, calls or signs in as it; the views of messages and members read it as Removed user. Others keep their calls with them, without a name. They are told, so that open pages change the name too. In the same change the user leaves every group (a group whose last owner this was gets all its remaining members as owners) and stays in its direct conversations, which can no longer be written in; a conversation without anybody left goes with its messages, and every conversation with messages or reactions of the user gets a new version.
- **Removing a device** withdraws the unused code of the user as well.

## Administrators

Administrators have their own names and passwords. They are no users: they
cannot call anybody, and a user never becomes one. There is no first password.
Whoever can use the socket creates an administrator and gets a link that is
valid for 30 minutes and works once. With it the administrator sets a password
of 12 to 128 characters.

| Rule | |
|---|---|
| A session ends | 30 minutes after the last click or key, at most 12 hours after signing in. Asking for news does not keep it alive |
| The password is asked again | before deleting a user, changing the password, and everything under "After an incident", if it was not entered in the last 10 minutes |
| Attempts to sign in | 20 a minute per name and 10 per address |
| Lost password | `admin reset`. It ends all sessions of that administrator |

The session is a cookie that scripts cannot read. A request that changes
something must come from the page of Nexus Admin itself (`Origin`). Every change checks
the session once more when it is saved, so nothing happens after it has ended.

### Audit records

Every administrative change leaves a record in the same transaction: who, what,
when, and about whom. Without a record, nothing changes. Attempts to sign in
that failed are recorded as well, at most 100 an hour. A record contains IDs,
no names, codes or passwords; the list shows the names of today. So it does not
bring back the name of a deleted user. Records stay for 365 days
(`Nexus:Audit:KeepDays`). Each one is also written to the log.

### State of the installation

`GET /admin/v1/status` returns the state of the server, the database, users and
devices, calls, and Meety. A part that could not be determined is `null` and
does not hide the others. Each value is determined every few seconds at most,
however many administrators look. Nexus asks Meety for its version and whether
the integration API is on, without the key and without creating a meeting. It
does not know who is in a meeting or how good sound and picture are.

### After an incident

| Function | Effect |
|---|---|
| Sign out everybody | Signs out all devices, withdraws all codes and ends all calls. Administrators stay signed in |
| Clean up after a restore | Ends calls, and removes codes, sessions and remembered starts of calls, that are older than the last start of the server. What somebody has used since stays |
| New encryption keys, only on the command line | Calls go on, and nobody is signed out |

They work in small steps, so calls go on meanwhile, and can be started again if
they were interrupted.

## Calls

A call is one attempt of a user to reach another one. The server alone decides
its state; clients show it and ask for changes.

```mermaid
stateDiagram-v2
    [*] --> connecting
    [*] --> busy
    connecting --> ringing: a device reports that it rings
    connecting --> provisioning: accept
    ringing --> provisioning: accept
    provisioning --> ready: the meeting exists
    connecting --> unavailable: 20 s
    ringing --> missed: 45 s
    provisioning --> failed: no meeting, or 30 s
    ready --> ended: hang up, meeting over, absent, or 4 h
```

The recipient can also decline until the call is accepted (`declined`). The
caller can cancel until it is `ready`; hanging up while the meeting is prepared has the same
effect (`cancelled`). `busy`, `unavailable`, `missed`, `declined`, `cancelled`,
`failed` and `ended` are final. What clients make of it, with all requests:
[Client API](client-api.md#states-of-a-call).

- **One call per user.** The table `active_calls` has the user as its key, so the database prevents a second one. Whoever calls somebody in a call gets `busy`.
- **Every state that is not final has a deadline.** It is applied before every look at a call and every action, so an action at the deadline or later is too late. A timer ends the calls that nobody asks about, also those that passed their deadline while the server was not running.
- **Repeating is safe.** An action that has been done already succeeds again without changing anything. A start carries a request ID chosen by the client; the same ID gives the same call until 10 minutes after its end.
- **One device accepts.** For the others the call has moved on.
- **Two who call each other** with the same type meet in one call: the second start accepts the first call.
- **A forgotten call** in the state `ready` can be named in the next start and is then ended by it.
- **Signed out means out.** Every action checks the device again while its user is locked.

Every answer contains the `revision` of the user, which grows with every
change to the calls, settings and devices of this user. A client ignores an
answer with a lower revision than it already knows. A refusal (`409`) contains
the same data as a success, so the client can continue from there. Calls of
other people look like calls that do not exist.

## History

Calls that are over stay for 30 days (`Nexus:Calls:HistoryDays`). What is left
of them is who, when, audio or video, and how they ended. Nexus does not know
how long people talked, because it does not see the meeting.

- **The server decides what is missed,** so all clients agree ([which calls](client-api.md#history)).
- **Each person clears only their own side.** The other one keeps the call. Once both have cleared it, or it is too old, the names are removed. What is left counts in the dashboard for 7 days and is then deleted.
- **Nothing disappears unseen.** `seen` and clearing name the `revision` of the history that is on the screen. If something has changed since, nothing happens.
- **A removed user** leaves the calls of others without a name. A user in a call cannot be removed before the call is over.

A change to the history raises the revision of that user, so the event stream
tells the other devices.

## Messages

Users write to each other in conversations. A conversation of two exists once per pair; a group has owners, who add
and remove members, name it and decide what new members may read. Only members learn that a conversation exists:
for everybody else it is not found, just like one that does not exist.

- **One order.** Each change locks the conversation. A message gets the next sequence number, and every change, also
  an edit or a deletion, raises the version of the conversation. A client asks for the changes since the version it
  has; with more than 200 of them it loads the newest page again.
- **Sent once.** A client names each message with an ID of its own and sends it again with the same ID after a lost
  answer.
- **What new members see.** A member reads the messages after the sequence at which they joined, unless the group
  shows everything (`history: all`). Coming back counts as joining again.
- **Read** is a sequence number per member that only grows, shared by all devices of the user.
- **The event** `conversations` goes to all members after the commit and names only the conversations, at most 16
  (more: none, so all); the client fetches the list, and an open conversation only if it is named. While it reads,
  further events make one more read, not one each.
- **Kinds.** Messages have a `kind`; today only `text`. Clients show kinds they do not know as not supported, so a
  later kind does not break them.

The text is stored as written: no end-to-end encryption ([privacy](security.md#privacy)).

## Meetings

A call says whether the other person has accepted. The meeting is everything
after that and belongs to [Meety](https://github.com/russlank/meety). Nexus
asks Meety for a meeting under the call's name, and lets each device of the two in when it asks: with a link of its
own, or with [media credentials](#media-credentials) for clients that show the conversation themselves.

```mermaid
sequenceDiagram
    participant B as Recipient
    participant N as Nexus
    participant M as Meety
    participant A as Caller
    B->>N: accept
    Note over N: Save: provisioning
    N->>M: POST /integration/v1/meetings (reference call:…)
    M-->>N: id, occurrence
    Note over N: Save: ready
    N-->>A: call, revision 46
    N-->>B: call, revision 46
    A->>N: join
    N->>M: POST …/admissions (caller)
    M-->>N: link
    N-->>A: link
```

- **In the background.** A worker finds accepted calls in the database, so it does not matter whether the recipient's browser is still there. It asks for at most four meetings at a time.
- **Never two meetings for one call.** The meeting's id is the call's (`call:<id>`), and Meety finds a running meeting under it instead of creating another. Nexus therefore asks again after "busy", a failure of Meety or no answer, up to three times within the call's deadline, and calls that were waiting for Meety when the server stopped are asked for again after the next start. Meety creates nothing after the deadline.
- **Restricted.** The meeting has no common link: only an admission leads in, and only the two devices of the call get one. Meety ends the meeting 2 minutes after its creation if nobody came, and soon after the last person has left.
- **Each admission is a connection of its own.** A link is good for 15 minutes and opens in the conversation: Meety skips its page for choosing devices, the microphone is on, the camera only in a video call. The caller has chosen the type and the recipient has seen it before accepting. Leaving the meeting closes the page.
- **The work belongs to one ownership of the database** (see below). If the server loses the database while it waits for Meety, it gives up the request and uses no answer that still comes; whoever owns the database next asks again.
- **A late answer is of no use.** If the call is over when Meety answers, the meeting is ended.
- **Every end of a call ends its meeting,** unless Meety has said that it is over: the end is written as a row of
  `meeting_ends` in the same change, and a worker sends it until Meety confirms it, also after a restart or under
  another owner of the database.
- **Links must lead to the configured Meety.** Scheme, host and port are compared, a user name is refused, and the path must be `/join` with the admission after `#`.
- **Links are secrets,** because whoever has one can enter. Nexus stores none: only the meeting's occurrence, which says which meeting under the call's name is the call's. Links appear in no log and no trace.

### Meetings without a call

A signed-in user can ask for a meeting. Nexus asks Meety for an ordinary one, checks the link in the same way, and hands it on. Nothing is stored, and the user is not busy.

- **The key stays on the server.** The user can create meetings, at most 20 an hour, and an operator can switch it off. Both protect the places that calls need.
- **Open, with Meety's settings.** The link is passed on to others, so everybody chooses the own devices on Meety's page.
- **Asked again** after "busy", a failure of Meety or no answer, up to three times: a meeting that nobody enters ends by itself.

**For later**, with a start and an end, Nexus asks Meety for a scheduled meeting instead
(`POST /integration/v1/scheduled-meetings`). Meety signs the link with its own secret and stores nothing either; the link
opens 15 minutes before the start and cannot be withdrawn. Without that secret Meety answers that it plans nothing, and
the user is told so.

- **By mail, if asked:** to the user's confirmed address and, if the operator switches it on, to at most 10 others. The
  text is fixed and has a calendar file. A place in the mail queue is held for every address before Meety is asked, so a
  full queue refuses before a link exists.
- **Limits in memory:** mails to others per user in a sliding day (50 by default). They start again with the server.

### Media credentials

They are another way into the same meeting, not another kind of meeting. The
question "may this device enter now?" has one answer in the code, for the link
and for the credentials:

```mermaid
sequenceDiagram
    participant A as Device
    participant N as Nexus
    participant M as Meety
    A->>N: media-credentials
    Note over N: May it have a link?
    N->>M: admission: credentials, name, caller or recipient
    M-->>N: address, token
    Note over N: May it still have the link?
    N-->>A: address, token
```

- **Asked twice,** because nobody is locked while Meety answers. If the call ended or the device was signed out meanwhile, the credentials are thrown away.
- **Each request is a connection.** Meety knows the two as `caller` and `recipient`, and counts their connections against the meeting's limit.
- **Nothing is stored** and nothing is logged. If Meety gives none, the call stays `ready`, and the device can ask again.
- **The address must be encrypted** (`wss`), except when Meety itself runs without HTTPS on this machine.

| Meety answers | The call | Log |
|---|---|---|
| `201` or `200` with an occurrence | `ready` | |
| `503` `server-busy` | Asked again after `Retry-After`, up to three times, if there is time; then `failed`, `noFreeMeeting` | Warning |
| Nothing, or another `5xx` | Asked again after 2 seconds, up to three times; then `failed`, `unavailable` | Warning |
| `400` naming `maxConnections` or `maxDurationMinutes` | Asked again without it: Meety's limit applies | Warning |
| `409` `reference-conflict` | `failed`, `unavailable` | Error |
| `410` `too-late` | `failed`, `unavailable` | |
| `401`, `404`, `429` or anything else | `failed`, `unavailable` | Error with the likely reason |

`noFreeMeeting` and `unavailable` are values of `failure` in the answers about
a call.

**When the meeting is over, so is the call.** People forget to hang up, and would
stay "in a call". So Nexus asks Meety about the meeting of every `ready` call,
every 2 minutes, one after the other, under the call's name:

```mermaid
flowchart LR
    Q["GET /integration/v1/meetings/call:…"] --> A{Answer}
    A -- "running, its occurrence" --> K[The call goes on]
    A -- "absent, or another occurrence" --> E["The call ends: ended"]
    A -- "Anything else, or none" --> K
    K -- "after 2 min, or a notification" --> Q
    K -- "after 4 h" --> E
```

- **Only a clear answer ends a call.** If Meety is away or busy, people may well be talking. Nexus writes one warning and asks again.
- **Presence per party.** A party is there while at least one of its connections is in the meeting; Nexus knows its
  connections by the participant id from its admissions. The second party has 2 minutes from `ready` to come while the
  first is there, and a party that has left has one minute to come back; then the call ends `absent`. Nexus reads the
  meeting once more at such a deadline, and every 15 seconds while Meety cannot answer. Absence counts from when Nexus
  saw it, and a party that joined and left between two readings counts as not having joined.
- **Meety decides when a meeting is over:** 2 minutes after it was created if nobody came, or soon after the last person has left. Asking does not keep a meeting alive.
- **Hanging up stays the quick way,** and the only one that ends the call while somebody is still in the meeting.
- **Notifications make it quicker.** With a notification secret, Meety sends signed notifications to
  `/integration/meety/v1/notifications` at the address for users. `meeting.ended` for the call's own occurrence ends the
  call at once; someone who comes or goes leads to a reading of that meeting. They are hints: a lost one changes nothing
  but the time, an unsigned, older than 5 minutes or repeated one changes nothing at all.
- **What no call needs is ended.** Every 2 minutes Nexus also reads Meety's list of its meetings. A `call:` meeting is
  ended when its call is over, or when there is no such call and the meeting is older than 5 minutes, for example
  after a backup was restored. A listing can be old by the time it is read: a call with another occurrence is decided
  by the meeting's status, and every decision is made under the call's lock. Other meetings are never touched.

## Events

A client learns about changes from an event stream (Server-Sent Events),
`GET /api/v1/events`. An event only says that there is something to fetch; it
contains no names and no state.

The first event of every stream is `sync`: fetch the current state. `call` has
the new revision. `presence` says that somebody has come or gone. `conversations` says that a conversation of the
user has changed. `heartbeat` comes after 5 seconds without another event.

```mermaid
sequenceDiagram
    participant A as Caller
    participant N as Nexus
    participant B as Recipient
    B->>N: Open the stream
    N-->>B: sync
    B->>N: Current state?
    A->>N: Start a call
    Note over N: Save, then tell
    N-->>B: call, revision 44
    B->>N: Current state?
    N-->>B: Revision 44, connecting
    B->>N: ringing
```

What a client has to do: [rules for clients](client-api.md#events).

**What the server promises:** every saved change is either passed to each open
stream of the users involved, or the stream is closed. A stream keeps only the
newest number and whether somebody has come or gone or a conversation has changed, so nothing can overflow. Streams are closed when a client takes
nothing for 10 seconds, and when the server stops, loses the database or does
not know the result of a commit. A device can have 10 open streams; one more is
refused and does not close the others.

A reverse proxy must pass events on at once. Use HTTP/2 there, because
browsers allow only about six connections per server otherwise.

The times are part of this protocol and therefore not settings.

## Notifications

A device that does not listen can be woken. A **provider** (`INotificationProvider`) is one way to do it; Web
Push is the first. Everything else is shared:

- **One table**, `notification_bindings`: device, provider, format, generation and the encrypted registration in
  the provider's own format. A new provider needs neither a migration nor a new route.
- **Three routes** under `/devices/current/notifications`, with the provider in the path.
- **One worker**, which only reads calls. Calls know nothing of it (a test of the folders checks that). Every
  second, and after every change, it looks for calls that ring for longer than 2 seconds, and wakes the
  recipient's devices that have not reported `ringing`: a listening page does so within that time. It wakes each
  registration once per call, while the call rings, with at most 8 at once and 3 tries. When the recipient has
  missed the call and not seen it, it wakes every registration once more, within 10 minutes of the end.
- It reads the candidates **in pages** of 200 in a fixed order (time, call, registration), ringing calls first,
  and goes on (at most 10 pages each) until its 8 places are taken: rows that were sent already cannot hide
  later ones.
- What has been sent is kept **in memory**, for a ringing call as long as it can ring at all (connecting plus
  ringing), so that a report of another device that gives the call more time causes no second wake. After a
  restart a device can be woken a second time for a call. The wake is empty, so that costs nothing, and the
  table stays small.
- A pause before another try grows from 2 to 30 seconds; a longer `Retry-After` of the service counts. A try
  that would come after the wake is of use is dropped.
- **New messages** have a worker of their own, so calls wait for nothing. Every 5 seconds it reads, per device
  with a registration and conversation, the newest unread message of others (in the conversation, or a reply in
  a thread of the own user) that is between 30 seconds and a day old, for users with `notifies_messages`. It
  wakes a device that has had no event stream for 30 seconds, and only for messages after that: when each device
  last had a stream open is kept in memory, and after a start every device counts as connected at the start.
  Once per device and conversation until the conversation is read past it or the device connects, at most 10 an
  hour per device and 50 per round, one try each. The device asks `GET /devices/current/news`.
- A registration that the provider calls **gone** is removed, unless the device has replaced it meanwhile (its
  generation has grown). A **refusal** concerns that registration only, and is logged with its reason. Only a
  fault that is certain to be shared (**broken**, for example its own settings) stops a provider until the next
  start, and it says so once in the log.

Web Push sends `POST` with an empty body, `TTL` (the seconds that the call still rings), `Urgency: high` and a
VAPID signature (ES256) for the origin of the push service. It answers 201; 404 and 410 mean gone, 429 and 5xx
later, any other status a refusal of this subscription. The startup refuses a key that cannot sign.

The page's service worker `push-worker.js` shows something for **every** wake, at once: Safari withdraws the
permission of a site whose wakes show nothing. It handles wakes one after the other, so a late answer cannot
overtake a newer one, and asks `GET /calls/current` and `GET /calls?missed=true` with the device's cookie, for
at most 4 seconds; otherwise it shows "Open Nexus to see your calls."

- **A call that rings:** "Alice is calling", tagged with the id of the call, quietly beside a visible page. It
  reports `notified`, so the caller sees "Notified…" and the call gets the time of ringing; if the answer says
  that the call has moved on, the notification goes. A second wake for the same call replaces it quietly.
- **A missed call:** the notifications of calls go, "Missed call from Alice" comes, and `newMissed` goes on the
  icon of the installed app (Badging API).
- **The page** closes what the worker showed of calls that no longer ring, and of missed calls once they are
  seen; it writes every count of the history to the icon, and clears it on signing out. A click opens or focuses
  Nexus, which asks for the current state.

**New versions.** The page is served with `no-cache` and its files are named by their content, so every start
has the build of the server. A page that stays open asks `/version` after every new connection (an update
restarts the server) and shows "Nexus has been updated." with **Reload** when the version or the commit has
changed; only the browser does so, as the desktop program has its own client. A new service worker takes over at
once: it serves no pages, so old and new cannot mix.

**The switch on the server is the consent.** A subscription belongs to the browser, not to the person signed
in: the client renews it only for a device that the server says is registered, so one left over from another
sign-in never turns the switch on. Changes of the switch run one after the other.

## Descriptions of the APIs

[client-openapi-v1.json](api/client-openapi-v1.json) and
[admin-openapi-v1.json](api/admin-openapi-v1.json) describe all requests,
answers and problems as OpenAPI 3.1. They are written from the code of the
server. Tests fail if a description differs from the code, or if a request or a
problem is missing in the guides to the [Client API](client-api.md) and the
[Admin API](admin-api.md). So nobody changes an API by accident.

## Web client

The client has four parts. A lint rule checks that each uses only what it may:

| Folder | Content | May use |
|---|---|---|
| `protocol` | Requests, event stream and the rules above | Nothing else |
| `app` | What the client does: sign in and out, manage devices, search, call, report ringing, choose the tone, fetch the link, follow the history and the settings | `protocol` |
| `platform` | What only a browser knows: whether the page is visible, the network is there and the computer has slept, the name of the device, opening and closing pages, sound, notifications, agreement between tabs | `app` |
| `ui` | Views in React | `app` |

Components, layouts and design tokens come from
[Meety Nexus UI](https://github.com/russlank/meety-nexus-ui) (`@meety-labs/ui`),
a separate library that knows nothing of Nexus. Only `ui` uses it, and only
through its public entry; the lint rule checks that, too. The client takes
the tarball of a library release; the lock file holds its hash.
**Settings** shows the version of the library beside the version of the server.

No module imports itself through others: `ci/import-cycles.mjs` checks both
web clients in the gates.

In `ui`, a page component (such as `ContactsPage` or `DevicesPage`) holds what
the page needs from `app` and gives the views only data and callbacks, so views
can be tested without a client. The commands of the present call live in the
workspace, not in its card, because the card moves between the details and the
corner. How the ready meeting is opened (a link to a new page) is given to the
call card from outside. What a user chose (page, person, search) lives in the
workspace of the signed-in account and starts afresh with the next sign-in.

`protocol` and `app` know neither React nor the page. The types in
`protocol/generated.ts` are written from the description of the Client API, so
a change that does not fit breaks the build.

- **Ringing is reported when somebody can notice the call:** it is on a visible page, it can be heard, or the system shows it. Otherwise the caller sees "Connecting…" and not "Ringing…".
- **Both sides hear it.** The called person hears their tone until somebody answers. The caller hears the waiting tone while the state is `ringing`, so it is never heard when nothing rings at the other end. The tones are calculated; there are no sound files.
- **One tab rings.** The tabs of a browser agree on it with a Web Lock. If that tab is closed, another one goes on. Browsers offer the lock only with HTTPS or on `localhost`; without it every tab rings.
- **The system can show a call, too,** also while another program is in front, if the user allows notifications. Again one tab does it, and the notification disappears as soon as somebody answers or mutes the call, or it is over. A click on it only brings the page to the front; the call is answered there. Where the page may not play a sound, the sound of the system stands in.
- **"Mute" is for one call in one browser.** The call goes on, other devices go on ringing, and it can still be answered. The setting `ring.sound` is for all calls on all devices.
- **Browsers allow sound only after a click or a key on the page.** Until then the page offers "Turn on sound", and leaves the ringing to a tab that may play.
- **Without a connection the call ends on the page at its deadline:** no tone, no buttons, "No connection". After reconnecting the page shows what became of it.
- **A page checks its stream at once** when it becomes visible or the network returns. After the computer has slept it opens a new one in any case. It notices the sleep because the time of day has moved on and the clock for timers has not; where that clock goes on, the silence is noticed as usual.
- **Browsers slow down a tab that has been hidden for some minutes:** its timers run only about once a minute. News from the server arrives all the same. But after the connection was lost, it can take about a minute until the page is connected again.
- **One click leads into the meeting.** Browsers allow a new tab only in a click, and when the meeting is ready nobody clicks. So calling and accepting open a second Nexus page at once. It follows the call and then becomes the meeting, without a connection back to Nexus. It closes by itself if the call comes to nothing. If the browser refuses the tab, "Open meeting" in the first page does the same.
- **The link stays in memory** and is dropped when the call ends.
- **Nexus never uses the camera or the microphone;** Meety does. The browser asks each person once whether Meety may, and Meety asks once for a name.
- **Missed calls count as seen when the page with the list is visible.** Until then the title of the page shows their number. They stay marked as new until the user comes back to the page the next time.
- **A start is repeated with the same request ID** if no answer comes, so one click never makes two calls.

## Nexus Admin

`Meety.Nexus.Admin` is an application of its own, with its own address. It
shares no code with the web client and uses only the Admin API. It has two
parts: `api` sends the requests and knows who is signed in, `ui` contains the
views.

- **When the session ends, the page shows nothing more.** It knows the end from `Nexus-Session-Ends` in every answer. Two minutes before, it says so.
- **Only a click or a key keeps the session alive.** The page then sends `Nexus-By-Person` with its next request. The overview fetches news every 5 seconds without it.
- **Something dangerous waits for the password.** If the server answers `confirmation-required`, the page asks for the password and repeats the request.
- **A code is shown once.** Leaving the page of the user removes it.
- **If Nexus does not answer,** the last values stay with a notice, and the page tries again by itself. It asks nothing while nobody can see it.

## Errors

Errors are `application/problem+json`. The `type`, for example
`urn:meety-nexus:code-not-valid`, keeps its meaning; texts may change. No
answer may be stored by browsers or proxies.

## One server per database

Only one server may change a database. Two things work together:

1. **A lock.** The server holds an advisory lock on a connection of its own. A
   second server waits for it for 30 seconds, which is enough for an update,
   and then stops. If the first one crashes, PostgreSQL frees the lock.
2. **The name of the owner.** The table `instance` has one row with a random
   ID. Whoever gets the lock writes a new ID there. Every change compares it
   first and keeps the row locked until it is finished.

The second part is needed because a connection can break without the server
noticing. Another server could then get the lock while the first one still
works. With the ID, the new owner waits for changes that are still running,
and after that the old one can change nothing.

```mermaid
sequenceDiagram
    participant A as Old server
    participant P as PostgreSQL
    participant B as New server
    Note over A,P: Connection with the lock breaks
    B->>P: Take the lock
    B->>P: Write the new owner ID
    Note over B,P: Waits for running changes of A
    A->>P: Change: is the owner still me?
    P-->>A: No
    Note over A: Refuses the change and stops
```

When the server loses its lock, it refuses changes at once, is no longer
ready, and tries to get the lock back. It stops if another server has it.

## Changing data

All changes go through `Changes` in `Storage`. A change is one short
transaction:

1. Check the owner.
2. Lock the rows of the users involved, always in the order of their IDs, so
   that two changes cannot block each other.
3. Take the time. Somebody who waited past a deadline is too late.
4. Decide, save and commit.
5. Tell the notifiers whose data have changed and which devices were removed.
   The result stays the same if this fails.

The row of a user is the lock for everything that belongs to that user.

**Cancelling.** A request can cancel a change only before its first
transaction begins. After that it is completed, even if the client has gone
and the change has to begin again.

**When something goes wrong:**

| Situation | Result |
|---|---|
| Waiting for a lock for more than 3 seconds | Refused, nothing changed |
| Another user turns out to be involved, for example the partner of a call | Begins again with all of them locked, for up to 3 seconds |
| Two changes in conflict, or connection lost before the commit | Repeated, three attempts in total |
| Connection lost during the commit | The server asks PostgreSQL whether the transaction was saved. Saved: continue normally. Not saved: repeat |
| PostgreSQL does not answer that question for 5 seconds | The result is reported as unknown. The change is not repeated |
| PostgreSQL says "saved", but has stopped or crashed since the change began | The same. After a crash PostgreSQL gives the ID of a lost transaction to a new one, so the answer may be about another change |

The work inside a change can therefore run more than once. It must not have
effects outside the database.

A client may repeat any request whose result it does not know: starting a call
carries a request ID, and an action that was done already is not done twice.

## Container

One image contains the server and both web applications. They are files in
`wwwroot/client` and `wwwroot/admin`, and each is handed out only at its own
entrance.

- **The proxy ends HTTPS.** Nexus never asks whether a request came with HTTPS: its addresses are settings. From a proxy it takes only the address of the caller, and only if the proxy is in a named network.
- **Headers** are the same for every answer, also errors: own files only (`Content-Security-Policy`), no camera and microphone, no frames, no referrer. Nothing may be stored except the files of the web applications, whose names change with their content.
- **No rights:** not root, no capabilities, a read-only file system. The socket for the commands is in memory.
- **The health probe** is the server's own program with `--probe`, so the image needs no other tools.

Health addresses, exit codes and metrics: [Operations](operations.md#is-it-running).

## Logs, traces and metrics

The server exports them with OpenTelemetry if a receiver is configured.
`Telemetry` in `Diagnostics` decides in one place what may leave the server:

- A request is recorded with its route, for example `/api/people/{id}`, never
  with its real path, search text, browser or the address of the caller.
- Every request begins a new trace. Trace IDs sent by a client are ignored.
- Database calls are recorded with the text of the command, without values,
  and only as part of a request or other named work. Health checks and the
  regular check of the ownership are left out, and so are event streams,
  which last for hours.
- Getting a meeting is a trace of its own, `nexus.meeting.create`, with the ID
  of the call and the outcome. The requests of a call have the same ID, which
  is how you find what belongs together. Nexus sends Meety no trace IDs.
- A receiver that is away does not delay requests.
