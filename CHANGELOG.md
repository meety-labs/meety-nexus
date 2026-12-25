# Changelog

All notable changes are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and versions follow
[Semantic Versioning](https://semver.org/).

## [Unreleased]

## [0.5.1] - 2026-12-25

Corrections from the review of 0.5.0: push for messages while a window is open but out of sight, edits that no
longer overwrite another device's change, cleared threads that stay away, and a full meeting that is not an outage.
Tested with Meety 0.5.1 and 0.5.0 and PostgreSQL 18.

Upgrading: set `NEXUS_VERSION=0.5.1` (Kubernetes: `newTag` in the overlay). No new settings and no changes to the
tables. `compose.meety.yaml` now starts Meety 0.5.1; Nexus still works with Meety 0.5.0. The discovery document
recommends Desktop 0.2.1, which needs this release to stop counting a window in the tray as read.

### Added

- The answer of `POST /calls/{id}/join` says how long the link can be used to enter (`expiresInSeconds`). The web client
  asks for a new link a minute before then and after the computer has slept, so **Open meeting** never offers an
  expired one.
- A full meeting is told apart from an outage: joining, a link for another device and media credentials answer
  `503 meeting-full` with `Retry-After: 10`. The web client says "The meeting is full. Waiting for a place." and keeps
  asking.
- On a touch screen the web client offers two buttons for attaching, **Photos and videos** and **Files**; a picture or
  video that did not load offers **Retry**; a picture much larger than the window is shown whole in the viewer (UI
  library 0.8.0).

### Changed

- The client API description requires `expectedContentRevision` (not null) when a message is edited, as the server
  always did, and lists `428 precondition-required`. Generated clients now require it.

### Fixed

- A late answer to marking a conversation as read no longer brings back older details (name, members, version) that
  had been replaced meanwhile.
- An edit in the web client saves against the revision it began from, also after another device's change has
  arrived on the screen: that change is no longer overwritten unseen; the edit gets `edit-conflict`, keeps its draft
  and saves knowingly the second time. Save with a file that is still uploading or was refused keeps the edit open
  instead of closing it and losing the draft.
- On Android, a page of Nexus that is open but out of sight shows new messages through the service worker. Before, it
  showed nothing, while the server sent no Web Push because the page was still connected.
- A window of Nexus that is open behind other programs no longer counts as read: new messages in the open
  conversation stay unread, so other devices are woken by push, and the window shows a notification of the system.
  Only a visible window with the focus marks messages as read. Programs that embed the client (`Platform.isSeen`,
  `onSeen`; the browser parts export `isSeen` and `onSeen`) get the same.
- Replies in a thread whose message the user cleared, or that came before the user joined, no longer appear in
  `changes`, in the news of a device or in push notifications. Repeating a send that was cleared since answers
  `message-not-found` instead of the cleared text, and still sends nothing twice.
- The device that took a call no longer comes back into its meeting with microphone and sound on while the user is
  still in it on another device: every entry while the user is present starts with everything off.
- A direct conversation whose other person was removed is read-only for edits and reactions too
  (`409 person-removed`), as for new messages. Deleting an own message still works.

## [0.5.0] - 2026-12-24

Calls in step with their meetings in Meety 0.5, joining from several devices, messages read and edited in a new way,
a discovery document that tells clients whether they fit, and removed accounts, photo locations and push for messages.
Tested with Meety 0.5.0 and PostgreSQL 18.

**Needs Meety 0.5.** Nexus uses Meety's new integration API; Meety 0.4 cannot create its meetings. Set
`MEETY_INTEGRATION_ID=nexus` and the key on both sides (see [deployment](doc/deployment.md)).

**Clients have to be updated:** messages are read on new routes, and edits name the revision they began from.
Clients of 0.4 get `410 client-too-old` when they read messages, and their edits are refused. The web client and
Nexus Admin come with the server. `@meety-labs/nexus-client` 0.5.0 is part of this release, and Meety Nexus Desktop
0.2.0 is the first Desktop for it: Desktop 0.1.x shows no messages with this server.

**This release adds tables and changes `calls`, so make a backup first.** Going back to 0.4.8 needs it. That also
concerns installations that follow `latest`. Calls that are `ready` during the update end at the next check.

Updating from 0.4.8, in this order: make the [backup](doc/deployment.md#update); update Meety to 0.5.0 and configure
Nexus as its integration (`MEETY_INTEGRATION_ID=nexus`, `MEETY_INTEGRATION_API_KEY`); take the files of the
installation of this version (`git pull`); with `compose.meety.yaml`, add `NEXUS_MEETY_NOTIFICATION_SECRET=` and a new
secret (`openssl rand -hex 32`) to `.env`; set `NEXUS_VERSION=0.5.0` and start it; then tell the people who use Desktop
to update to 0.2.0, which the server names in `/.well-known/meety-nexus`. `backup.sh` saves its sets in a new layout
(see below). Open pages of Nexus say that they should be reloaded.

### Changed

- A call's meeting is restricted and named after the call. Meety finds it again under that name, so Nexus asks again
  after "busy", a failure of Meety or no answer (up to three times), and calls interrupted by a restart are asked for
  again instead of failing.
- `POST /calls/{id}/join` gives each request a link of its own, good for 15 minutes. After `503` the call is still
  `ready`: ask again. `media-credentials` is a connection of its own for each request, too.
- Meetings without a call are open meetings with Meety's settings; their link has the form `…/join#…`.
- Nexus stores no links to meetings any more, only which meeting a call has. `keys renew` ends no calls.
- Limits that Meety's operator sets lower than Nexus asks for are left out, and Meety's apply.
- Calls and meetings are kept in step. Every end of a ready call ends its meeting, also after a restart. A call ends
  `absent` when the second party does not come within 2 minutes of `ready`, or a party that has left does not come
  back within a minute, while the other is there (`Nexus:Calls:JoinAllowanceSeconds`, `AbsenceSeconds`).
- The time limit is 4 hours (`Nexus:Calls:ReadyMinutes`), ends the meeting too, and `0` switches it off. The web client
  says so 5 minutes before, and why a call has ended.
- Nexus takes Meety's signed notifications (`Nexus:Meety:NotificationSecret`, `NotificationKeyId`): the end of a
  meeting ends its call at once, and someone who comes or goes is noticed soon. `compose.meety.yaml` switches them on
  and needs `NEXUS_MEETY_NOTIFICATION_SECRET`. The meetings of ready calls are read every 2 minutes instead of 30 s.
- Meetings that no call needs any more are ended, also after a backup was restored.
- Every device of the two users may join a ready call (Join here), not only the two of the call; `409
  on-another-device` is gone. While the user is in the meeting from another device, `join` says `alsoElsewhere` and
  the link enters with camera, microphone and sound off.
- `POST /calls/{id}/join-elsewhere`: a personal link for a browser without Nexus, valid for 5 minutes, shown by the
  web client as text and QR code (Join from another device).
- `join` takes `onLeave` (`close`, `return`, `closeOrReturn`): Meety's page goes back to the web client after
  leaving. Meety needs the web client among its return origins (`MEETY_INTEGRATION_RETURN_ORIGIN` there;
  `compose.meety.yaml` sets it); otherwise the page closes and Nexus writes a warning.
- The web client says "End call" instead of "Hang up".
- The [example client](doc/api/example-client.py) says how a call ended also when the end of its meeting arrives
  first.
- Messages are read on three routes. `GET …/messages` has the history of the conversation without replies,
  `GET …/threads/{message}/replies` the replies with their `root`, and `GET …/changes?after={position}` every message
  and reply that changed after a position, with `hasMore`, `reset` and `visibleAfter`. What changed together always
  comes in one answer, also when the answer would be too large. `since` and `thread` are gone, and so are `version`
  and `root` in answers of the conversation.
- An edit needs `expectedContentRevision`, the `contentRevision` of the message that it began from; without it the
  answer is `428 precondition-required`. If the message changed since, the edit is refused with `409 edit-conflict`
  and the message as it is now. The web client then shows it and keeps the draft.
- Checking and sweeping the files run as jobs: `POST /admin/v1/files/verify` and `/files/sweep` answer `202` with the
  job, which `GET /admin/v1/jobs/{id}` follows to its outcome. One of each kind runs at a time (`409 job-running`), so a
  proxy timeout no longer leaves the outcome unknown. The audit records the end as `jobDone` or `jobFailed`. Nexus
  Admin shows how many files were checked so far; the command line waits as before. A sweep leaves objects that got
  their record while the store was listed.
- Repeating a send with the same request ID answers with the message as it is now, also after an edit, and deleted
  after a deletion, instead of `request-id-reused` and `message-not-found`.
- A deleted account stays as Removed user: its messages and reactions keep their author, with `removed: true`, the name
  `Removed user` and an empty login name, instead of no author. It leaves its groups and stays in its direct
  conversations, which can be read but no longer written in (`person-removed`). Name, login name, e-mail, picture,
  devices, settings and personal lists are deleted as before, and the login name is free again. Messages of accounts
  deleted earlier get one shared Removed user. `status` counts removed accounts.
- `backup.sh` saves each run as one set, `backups/<time>/` with `nexus.dump`, `files.tar`, `nexus.env` and a
  `manifest` with checksums, and publishes it only when it is complete. A failed or overlapping run leaves the sets
  before it as they were; rotation keeps 14 whole sets, the 3 newest with files. `./backup.sh check <set>` refuses an
  incomplete, changed or mixed set before a restore. Backups of earlier versions stay where they are; delete them by
  hand. The [restore](doc/operations.md#restore) uses the new names.

### Added

- `GET /.well-known/meety-nexus`, the discovery document, without signing in: the server's version, the contract
  of the Client API and the oldest one that still works, and per kind of client the minimum and recommended
  versions with where to download them. Format 1 keeps its fields in every release, also before 1.0.0, and so does
  `GET /version`; its shape is `doc/api/discovery-v1.schema.json`. Operators may name the installation and their own
  downloads (`Nexus:Discovery:…`). `410 client-too-old` names the document in `discovery`.
- Clients send `Nexus-Client: <kind>/<version> contract=<major.minor>`. The server counts requests by kind and
  contract (`nexus.client.requests`) and logs it when an event stream begins. The web client sends it; the client
  package has `Api.discovery()`, `fit()` and the `client` option.
- The client guide follows a client through its life with Nexus: first contact, signing in, the event stream,
  following a conversation, sending and editing, coming back, and staying compatible. Diagrams show each step, a
  table says what a client must, should and may keep, and examples in JavaScript and curl go with each stage.
- Push notifications for new messages: a device with notifications for calls that has not been connected for 30
  seconds is woken for new messages from others, once per conversation until it is read, at most 10 times an hour.
  The service worker asks `GET /devices/current/news` and shows "New message from Ada" per conversation, never the
  text; a click opens the conversation. An open page out of sight shows the same itself. On for every account;
  **Settings → Messages → Notify me about messages** (`notifiesMessages` on `/account`) turns it off.
- The server removes the location (the GPS part of EXIF, and XMP) from JPEG, PNG and WebP photos that users send,
  without encoding them again. Each user decides in **Settings** (`removesPhotoLocation` on `/account`); new accounts
  begin with the default in Nexus Admin (**Users → New users**, `/admin/v1/settings`), which is on. An upload answers
  `locationRemoved`. HEIC and video are sent as they are.
- `@meety-labs/nexus-client` contains `openapi.json`, the description of the Client API of its release.
- The table of call states: what each command on a call does, by state and role, and what each deadline does, in
  the [Client API](doc/client-api.md#what-each-command-does) and as `doc/api/call-states.json`, also in
  `@meety-labs/nexus-client`. A test checks both against the rules of the server.
- The event `conversations` names the conversations that have changed (`ids`), so a client reads an open conversation
  only when it is among them.

### Fixed

- `Location` of a new conversation, message or file is its address from the root of the server; for messages and files
  it was wrong when resolved against the request.
- An answer with messages stays below 2 MiB, so the desktop app (4 MiB) takes every page, also of long text full of
  emoji; `limit` counts changes too. The web client no longer repeats a request whose answer the desktop app found
  too large: it asks for a smaller page or the newest page instead.
- The API description declares uploads and downloads as raw bytes of any type, with `Range`, `If-Range`,
  `If-None-Match`, `206`, `304` and `416`, and that `text` may be left out of a message with files.
- In the web client, more than three files chosen at once could be refused in the desktop app, and the message sent
  without them. Files now upload two at a time from one queue for all drafts and edits; a refused file stays with
  Retry and Leave out, and the message waits until one of them is chosen.
- Deleting old calls once an hour no longer delays calls whose time is over: it has a loop of its own.
- File bytes that cannot be deleted no longer stop the deletion of other files; they are tried again 15 minutes later.
- The daily sweep keeps at most 10,000 objects without a file in memory; it counts the rest.
- Push wakes: devices already woken at the front of a long list no longer hold back later calls; each round goes on
  where the last one stopped.
- In the web client, messages still on their way were given up when another conversation was opened. They are now
  sent on, each once, and wait in their conversation until they are delivered, sent again or discarded; signing out
  gives them up. Nothing is stored on the device.
- In the web client, a conversation removed or changed beyond the first page of the list stayed as it was. The list is
  now read again from the start, as deep as it was loaded.
- In the web client, a burst of changes made one read each of the list and the open conversation; now one more read
  after the current one.
- A thread with more than 50 replies opened on a reply instead of the message it answers, and counted only the loaded
  replies. The web client now shows the root from `root` once and first, with the count of the server.
- In the web client, an edit to an older message made the next older page skip messages, and an older page that
  arrived after the history was cleared brought cleared messages back. The history now reads back from where its pages
  end, an older edit waits for its page, and answers from before a clear are dropped, also in an open thread.
- A file that expired while its message was being sent could be sent and then deleted. Now the message is refused, or
  it is sent with all its files and they stay.
- A repeated send with other files answered with the first message. Now only the same thread, text and files count as
  the same send; anything else is `request-id-reused`, and a repeat of a deleted message is `message-not-found`. A
  repeat no longer counts as a sent message in the metrics.
- Deleting an account left groups without owner when it was their last one, and other devices kept its name on
  messages and its reactions. Now all remaining members of such a group become owners, a conversation that has nobody
  left goes, and devices learn of the changes. `status` counts what deletions before this version left behind; nothing
  removes it on its own.
- A message that was gone when the answer to its sending or editing was written gave an error 500; now it is
  `message-not-found`.

## [0.4.8] - 2026-12-22

Messages: conversations between two people and in groups, with threads, reactions and files. Tested with Meety 0.4.3
and PostgreSQL 18.

**This release adds tables, so make a backup first.** Going back to 0.4.7 needs it. That also concerns installations
that follow `0.4` or `latest`.

Updating from 0.4.7: make the [backup](doc/deployment.md#update), take the files of the installation of this version
(`git pull`), then set `NEXUS_VERSION=0.4.8`. Compose creates the new volume `files` for files in messages, and
`backup.sh` saves it too; in Kubernetes the claim `meety-nexus-files` is new. No setting has to change, and every Meety
0.4.x works. Messages and files are on; `NEXUS_MESSAGES=false` and `NEXUS_ATTACHMENTS=false` switch them off. Messages
are stored readable on the server, without end-to-end encryption. The desktop program shows no messages yet; it keeps
working for calls. Open pages of Nexus say that they should be reloaded.

### Added

- Messages: private conversations between users, with one per pair of people and groups with owners. Members of a
  group see what is written after they join, unless its owners choose that they see everything. Messages can be
  edited and deleted by their authors, are sent exactly once also after a lost answer, and count as read on all
  devices of the user. The web client has a **Messages** page and a **Message** button on contacts. Switched on by
  default; `NEXUS_MESSAGES=false` switches it off, and `Nexus:Messages:*` sets the limits. Messages are stored readable on the server, without
  end-to-end encryption. The Client API has the requests under `/conversations` and a `conversations` event.
- Messages: threads of one level (replies to a message, shown beside the conversation and counted under it), and
  notices of typing (`POST /conversations/{id}/typing` and a `typing` event, passed on and not stored). The web client
  shows messages in the manner of a chat: grouped by author and day, the newest just above the composer, with small
  buttons on hover. A new message from somebody else sounds; **Settings**, **Messages** chooses the sound or switches
  it off (`message.sound` for all clients).
- Messages: reactions. Members put emoji on messages (`PUT /conversations/{id}/messages/{message}/reactions`); a
  message lists them with counts and who put them there. Web addresses in messages can be clicked and open in a tab
  of their own.
- Web client: **Text size**, **Message text size** and **Display size** under **Settings**, **Appearance**, for this browser. On touch
  screens a tap on a message shows its buttons below it; **Always show message buttons** keeps them there. Messages
  in Arabic, Hebrew and other such languages read from the right.
- Messages: **Clear history** hides the messages of a conversation for the own user only, on all devices
  (`PUT /conversations/{id}/cleared`). **Delete conversation** deletes it with its messages for everybody: owners of a
  group, or either of the two in a direct conversation (`DELETE /conversations/{id}`).
- Messages: files. Members upload files (`POST /conversations/{id}/attachments`) and send them with a message
  (`attachments`); members who see the message download them, pictures also to be shown. A file goes with its
  message or conversation, and files never sent are removed after a day. A lost file stays in its message, greyed.
  Limits of 25 MB per file and 2 GB per user, adjustable; `NEXUS_ATTACHMENTS=false` switches files off. The bytes are
  kept in a new volume `files` (`Nexus:Files:Folder`), which belongs in the backup; `backup.sh` saves it. `GET
  /account` tells clients the limits in `features.attachments`. Pictures, sound and video open in a viewer in the
  web client and play there; every file has buttons to download it and, if the browser shows it, to open it in a tab.
  An edit can add files to a message and remove them (`attachments` in `PATCH …/messages/{message}`). Pictures show
  a small preview before they are sent.
- Files: upkeep of the store. Every hour a share of the files is checked in the store (all within 7 days): a file
  without its bytes becomes lost, bytes that are back make it ready again. Once a day objects that no file has, for
  example after a restore of an older database, are set aside for 30 days instead of deleted; a sweep of more than
  1,000 objects or 5% of the store stops and waits for an administrator, and so does the sweep after `cleanup`. Nexus
  Admin has a **Files** page, the Admin API `/files`, and the commands `files`, `files verify`, `files sweep` and
  `files quarantine`. New settings `GraceHours`, `QuarantineDays` and `VerifyDays` under `Nexus:Attachments`.

### Changed

- .NET 10.0.16, and newer MailKit, OpenTelemetry and, for the development stack, Aspire. The development stack no
  longer uses a YamlDotNet with a known vulnerability.
- The web client uses Meety Nexus UI 0.7.0.

## [0.4.7] - 2026-12-21

Invitations with which people create their own account, and help in the browser to install Nexus and to get the
desktop program. Tested with Meety 0.4.3 and PostgreSQL 18.

**This release adds a table, so make a backup first.** Going back to 0.4.6 needs it. That also concerns installations
that follow `0.4` or `latest`.

Updating from 0.4.6: make the [backup](doc/deployment.md#update), then set `NEXUS_VERSION=0.4.7`. No setting has to
change, and every Meety 0.4.x works. Invitations need no mail server; with one, Nexus can also send them. In the
desktop program, accounts are created with an invitation from its next version on; until then, open the invitation in a
browser. Open pages of Nexus say that they should be reloaded.

### Added

- Invitations: under **Invitations** in Nexus Admin, an administrator creates a link with which one person creates
  their own account and chooses their login name. It is shown as a link to copy and as a QR code, and can be sent by
  mail with both. Valid for 3 days by default (`Nexus:Accounts:InvitationHours`), or until a chosen time up to 30
  days; it can be withdrawn. The account gets the address the invitation was sent to. Also on the command line
  (`invitation create`, `list`, `withdraw`) and in both APIs. Signing out everybody withdraws open invitations too.
- **Settings → Apps** in the browser: install Nexus as an application (an **Install** button where the browser
  offers it, otherwise the way for this browser, such as Add to Home Screen on iPhone), the download of Meety Nexus
  Desktop on computers, and a short explanation of how calls reach you. Not shown in the desktop program.

## [0.4.6] - 2026-12-19

Notifications for closed browsers, and the corrections of a review of 0.4.5. Tested with Meety 0.4.3 and
PostgreSQL 18.

**This release changes the tables, so make a backup first.** Going back to 0.4.5 needs it. That also concerns
installations that follow `0.4` or `latest`.

Updating from 0.4.5: make the [backup](doc/deployment.md#update), then set `NEXUS_VERSION=0.4.6`. No setting has to
change, and every Meety 0.4.x works. Notifications stay off until you set `NEXUS_WEB_PUSH=true` with a key. **Before you
do, update the Desktop program to 0.1.7**: earlier versions lose track of a call to a phone that only shows the
notification. Open pages of Nexus say that they should be reloaded.

### Added

- Notifications for closed browsers, also Chrome on Android and Nexus on the Home Screen of an iPhone or iPad: with
  `NEXUS_WEB_PUSH=true` and a key, each device can be woken for calls under **Settings**. The notification names the
  caller; a call that was not answered shows as missed, with the number on the icon of the installed app. The wake is
  empty: the push service learns no name, call or link, because the browser asks Nexus. See
  [Notifications](doc/deployment.md#notifications). The Desktop program keeps its own connection and needs none of it.
- While only the notification shows a call, the caller sees **Notified…** instead of **Ringing…**, and the call has
  the time of ringing.
- A page of Nexus that stays open, as an installed app on a phone does, says "Nexus has been updated." with
  **Reload** after the server has been updated.
- Client API: the call state `notified` and `POST /calls/{id}/notified`; `GET`, `PUT` and
  `DELETE /devices/current/notifications/…`, the same for every provider.

### Fixed

- The client accepts a call state that it does not know and treats it as "nothing to do", as the guide says;
  before, it refused the whole answer.
- "Show older" during a refresh that stops at five pages fetched nothing until a second click.
- Invitation counts of users who send no more mails are forgotten after a day.
- Planning took whatever the device made of a time that the clock skips or shows twice: 02:30 on the day the clock
  goes forward became 03:30. Both are refused now, as on Meety's own page. A meeting that ends the next day says so.
- One long event stream kept a little memory for every piece it had read, until it ended. Programs that stay open,
  such as the Desktop, grew slowly.
- Inviting more others at once than `NEXUS_INVITATIONS_PER_DAY` allows ended in an error of the server. It is refused
  as `invalid-meeting` now. Only mails that were queued count: a refused request (a full queue, wrong times) costs
  nothing.
- The plan form always offered 09:00 to 10:00 today, also later in the day. It offers the next full hour now, and
  keeps times that were typed while they still lie ahead.
- After a planned meeting, the next plan started with the guests of the last one. It starts without them now; a plan
  that the server refuses keeps what was typed. **Cancel** waits for an answer, because the server may still mail the
  meeting, and the result says that the mail is queued rather than sent.
- **Show older** during a refresh of the history lost what it had loaded when the refresh ended. The refresh loads it
  now. A refresh fetches at most five pages again (250 calls) instead of everything on the screen, one page after the
  other; older calls can be loaded again. Paging also stops on a page that brings nothing new.
- With `NEXUS_PRESENCE=false`, saving and removing contacts still noted people to tell, and nobody ever took them out.
  Nothing is noted now.

## [0.4.5] - 2026-12-18

Meetings for later with their links by mail, and the corrections of a review of 0.4.4. Tested with Meety 0.4.3 and
PostgreSQL 18.

Updating from 0.4.4: set `NEXUS_VERSION=0.4.5`. The tables do not change, and no setting has to. To let users plan
meetings, give Meety a signing secret (`MEETY_SCHEDULING_SIGNING_SECRET`, see
[Configuration](doc/configuration.md)); without it they get meetings for now, as before. Mail to others stays off until
you set `NEXUS_INVITATIONS=true`.

### Added

- Meetings for later: users choose the day and the time, and get a link that opens 15 minutes before the start.
  Meety plans them (every Meety 0.4.x, with `MEETY_SCHEDULING_SIGNING_SECRET`); Nexus keeps nothing. `setup.sh` sets the
  secret for new installations with Meety.
- The link can be mailed to the user, with a calendar file. `NEXUS_INVITATIONS=true` lets users mail it to others
  too: at most 10 addresses a meeting and 50 mails per user a day (`NEXUS_INVITATIONS_PER_DAY`). The text is fixed.
- Client API: `POST /meetings` takes `startsAt`, `endsAt`, `mailMe` and `invite`; `GET /account` tells
  `invitations`. Without a body it works as before.

### Fixed

- The history showed older calls as they were when they were loaded: names, whether somebody can be called, and
  calls that are no longer kept. Now the client fetches everything on the screen again after a change, and drops
  an answer that comes too late.
- The cleanup after a restore also removes codes sent by e-mail, but did not count them. Nexus Admin then said
  that nothing was left and offered no cleanup. They are counted now, in the preview and in the result.
- Clients were not told when calls left the history because they were too old, or when an administrator changed
  only the login name of a user or disabled or enabled them. They are told now, without reconnecting.
- Signing out everybody (`revoke-all`) left codes that confirm an e-mail address. They are withdrawn now, as the
  Admin API says.
- With too many mails waiting, asking for a new address replaced the code for the address that was waiting, although
  no mail went out. Now it is refused before anything changes.

## [0.4.4] - 2026-12-16

Who is connected, pictures, e-mail addresses, sign-in by e-mail, and new meetings without a call. Tested with
Meety 0.4.3 and PostgreSQL 18.

**This release changes the tables, so make a backup first.** Going back to 0.4.3 needs it. That also concerns
installations that follow `0.4` or `latest`.

Updating from 0.4.3: make the [backup](doc/deployment.md#update), then set `NEXUS_VERSION=0.4.4`. No setting has to
change. Every Meety 0.4.x works. Seeing who is connected and new meetings are on; `NEXUS_PRESENCE=false` and
`NEXUS_MEETINGS=false` switch them off. Mail, sign-in by e-mail and Gravatar are off until you switch them on.

### Added

- People who have saved each other in their contacts see whether the other one is connected. Everybody can hide it
  (`NEXUS_PRESENCE` switches it off for all).
- Users can have an e-mail address, which they confirm with a code. With `NEXUS_EMAIL_SIGN_IN` they get their
  codes to sign in by e-mail. It needs a mail server: [Mail](doc/deployment.md#mail).
- Pictures of users, uploaded or, with `NEXUS_GRAVATAR`, taken from Gravatar.
- **New meeting**: a signed-in user gets the link of a new meeting, to open it or pass it on, without knowing a
  creation key of Meety (`NEXUS_MEETINGS`).
- Nexus Admin, the Admin API and the command line: addresses and pictures of users, the state of the mail server,
  and a test mail (`./nexus mail test`).
- Programs can choose their token when they sign in, so a lost answer costs no code.

### Changed

- New installations from the presets `complete` and `existing-meety` sign out devices that had no contact for 180 days.
  Existing ones stay as they are; set `NEXUS_REMOVE_DEVICES_AFTER_DAYS` to have it too.
- The web client uses Meety Nexus UI 0.2.0.

## [0.4.3] - 2026-12-16

Nexus says when Meety is too old for it. Tested with Meety 0.4.3 and
PostgreSQL 18.

Updating from 0.4.2: update Meety to 0.4.3 first, then set
`NEXUS_VERSION=0.4.3`. With `compose.meety.yaml`, `git pull` brings Meety 0.4.3
as well. No setting has to change, and the tables stay the same: going back to
0.4.2 needs no backup. Meety 0.4.2 works too.

### Added

- Nexus Admin, `./nexus status` and the log say when Meety is too old for this Nexus, and which
  version it needs. The Admin API has `meety.updateTo` for it.

### Changed

- The web client uses Meety Nexus UI 0.1.1: the search field shows the focus like
  every other control, and a question is no longer cancelled by a click inside its own box.
- Release notes on GitHub name the digest of the image.

## [0.4.2] - 2026-12-13

The communication client as a package for other programs, a start that can be
tried again, and meeting tabs that close after leaving. Tested with Meety 0.4.2
and PostgreSQL 18.

Updating from 0.4.1: update Meety to 0.4.2 first, then set
`NEXUS_VERSION=0.4.2`. With `compose.meety.yaml`, `git pull` brings Meety 0.4.2
as well. No setting has to change, and the tables stay the same: going back to
0.4.1 needs no backup. Meety 0.4.1 works too; its meeting tabs stay open after
leaving.

### Added

- The communication client as a package for other programs, such as a desktop
  client: `npm run pack:client` (core, browser parts and views; see
  [development](doc/development.md#the-client-as-a-package)).
- Each release on GitHub carries the client package and its SHA-256.
- A program that shows the client can add its own settings to the Settings
  page and decide what a click on a notification does.
- With Meety 0.4.2 or later, leaving a call's meeting closes its tab (or
  says it can be closed). Older Meety servers keep their own page.

### Fixed

- A page whose server did not answer at the start showed "Connecting…" for
  ever, and an address that is not Nexus was never asked again. Now it says
  "No answer from Nexus." with "Try again", and tries again when the network
  returns or the computer wakes up.
- A call whose start was being repeated after a lost answer could be started
  for the next account when somebody signed out and in again meanwhile. Signing
  out now also cancels requests that are under way.
- A notification that the system showed only after the call had ended counted
  as noticed.
- Answers of the server that do not fit the Client API are refused instead of
  being taken in part. A very long event, or a very long waiting time named by
  the server, no longer fills the memory or makes the client ask again and again.

## [0.4.1] - 2026-12-13

A new look of the web client, and Nexus stops at once when it refuses the
database's certificate. Tested with Meety 0.4.1 and PostgreSQL 18.

Updating from 0.4.0: update Meety to 0.4.1 first (during a meeting the screen
stays on), then set `NEXUS_VERSION=0.4.1`. With `compose.meety.yaml`, `git pull`
brings Meety 0.4.1 as well. No setting has to change, and the tables stay the
same: going back to 0.4.0 needs no backup. Meety 0.4.0 works too.

### Changed

- New look of the web client: pages for contacts, history, devices and settings
  in a rail, on phones at the bottom; the list of people beside the details of one
  person, with the last calls; a light and a dark theme.
- Icons from Lucide.
- The bars stay in place; only the content scrolls, and the search stays at
  the top of a long list.
- Chrome and Edge can install the client as an application
  ([guide](doc/user-guide.md#install-nexus)).
- Missed calls count as seen when **History** is opened, no longer as soon as the
  page is visible. Their number is on **History**.

- All pages use the components of Meety Nexus UI (`@meety-labs/ui`), a separate
  library. The look stays the same.
- Sound for incoming calls is a switch for screen readers, too.
- While a new search is on its way, the people found before are shown faded,
  with "Searching…".
- **Settings** shows the version of Meety Nexus UI.
- The web client takes Meety Nexus UI 0.1.0 from its GitHub release.
- The gates check that no module of a web client imports itself through others.
- If the database's certificate is refused at the start (another name, an unknown issuer,
  expired), Nexus stops at once with exit code 3, instead of trying again for a minute.

### Fixed

- Initials of a name use letters only: "Ann (2)" gives "A".
- After signing out, the next sign-in starts on Contacts with nobody chosen;
  before, the page and the person of the previous account stayed.
- A double click on a call button places one call, not two.
- Ctrl K no longer moves to a hidden search field on phones.
- The details of a person no longer say "No calls yet" while the history is
  loading, or when only part of it is loaded.
- A call keeps its waiting button and its problem when it moves between the
  details and the corner.
- A failed change of the ringing no longer hides the success of a later one.
- A link that cannot be copied says so.
- After a question is answered or closed, the focus returns to its button.

## [0.4.0] - 2026-12-11

Clients can show the conversation themselves, and Nexus can run on Kubernetes.

**Take Nexus and Meety with the same first two numbers.** Nexus 0.4 belongs to
Meety 0.4, and the versions 0.2 and 0.3 of Nexus do not exist
([guide](doc/deployment.md#which-meety)). Tested with Meety 0.4.0 and PostgreSQL 18.

Updating from 0.1.0: update Meety to 0.4.0 first, [back up](doc/operations.md#back-up),
then set `NEXUS_VERSION=0.4.0`. With `compose.meety.yaml`, `git pull` brings
Meety 0.4.0 as well. No setting has to change. The tables change at the first start:
the way back to 0.1.0 needs the backup.

### Added

- Clients can show the conversation themselves: `POST /calls/{id}/media-credentials`
  in the Client API gives the two devices of a call what LiveKit's SDKs need,
  instead of the link and under the same conditions
  ([guide](doc/client-api.md#with-a-client-of-your-own)). This needs Meety 0.4.0;
  with 0.3.2 everything else works.
- A call that has ended says why: `endReason` in the Client API is `hungUp`,
  `meetingOver`, `timeLimit` or `other`. A client that shows the conversation itself
  needs it, because after `timeLimit` the two may still be talking
  ([guide](doc/client-api.md#when-a-call-ends)). The server adds a column
  to its table of calls at the first start.
- Example for Kubernetes with Kustomize: Nexus, PostgreSQL, both addresses and
  rules for the network ([guide](deploy/kubernetes/README.md)).
- Nexus Admin can be opened to everybody at an address of its own, also with
  Docker Compose: `NEXUS_ADMIN_ALLOWED_NETWORKS=0.0.0.0/0,::/0`. `verify.sh` warns
  about it. What that risks, and what is safer, is in the
  [security guide](doc/security.md#nexus-admin-on-the-internet).

### Known limitations

- Calls ring only while Nexus is open in a browser, or in a client of your own
  that is connected. There are no push messages.
- Meety asks for a name when a browser joins its first meeting. It does not know
  the name from Nexus yet. Clients of your own enter with the name from Nexus.
- Media credentials cannot be withdrawn: they let one of the two into this one
  meeting for about five minutes. Nexus takes nobody out of a running meeting.
- Clients of your own are tested with LiveKit's package for Python, not on phones.
- Until version 1.0.0 both APIs can still change. The changelog says so.
- Administrators sign in with a password only; there is no second factor. Keep
  Nexus Admin closed to the outside if you can.
- The `arm64` image has not been tried on such a machine yet. It has the same
  application files as the one for `amd64`.

## [0.1.0] - 2026-12-11

The first release: people on your server call each other by name, it rings on all
their devices, and after accepting they talk in a Meety meeting.

Tested with Meety 0.3.2 and PostgreSQL 18. How to begin:
[Deployment](doc/deployment.md).

### Added

- Logo, icons, colours and typeface that match those of Meety.
- Server with health and version endpoints. It creates and updates its tables
  in PostgreSQL, and makes sure that only one server uses a database.
- `migrate` command for databases where the server may not change tables.
- Web client: sign in with a code, find people, call them and accept. Both are
  then connected at once, with the camera on only in a video call. After a call,
  one click calls the same person again.
- Call history with missed calls, calling back from an entry, and clearing the
  own history. Calls are deleted after 30 days, or another time set by the
  operator.
- Ringing sound for both sides. The called person can mute a call, turn the sound
  off for all devices, and choose a tone.
- Notifications of the system for incoming calls, if the user allows them. Several
  tabs of a browser ring once and show one notification.
- Settings of a user in the Client API, as pairs of key and value. Every client
  can add its own ones.
- Description of the Client API for other programs.
- Development stack that starts PostgreSQL, Meety, LiveKit, the server and the
  web client with one command.
- Users, managed by the operator on the command line: create, list, rename,
  disable, enable and delete them, create and withdraw codes, and remove devices.
  Browsers and programs sign in with a one-time code and can search for other
  users.
- Nexus Admin, a web application of its own for the people who run the server:
  manage users, codes and devices, see the state of the installation and read the
  audit records.
- Administrators with their own names and passwords, created on the command line.
  Their changes are recorded: who did what, when, and about whom.
- State of the installation: server, database, users, devices, calls and Meety.
- After an incident or a restore: sign out everybody, remove temporary data from
  before the last start, and renew the encryption keys.
- Metrics of calls, meetings, event streams and sign-ins.
- Devices that were not used for a number of days can be signed out
  automatically. Off by default.
- Own devices: see them, rename them, sign them out, and add another one with a
  code, a link or a QR code.
- Personal directory: mark people to find them again and call them.
- Calls between two users: start, ring, accept, decline, cancel and hang up, with
  time limits.
- Needs Meety 0.3.2 or newer. Before Meety 1.0.0 a newer version can change its
  integration API, so every release of Nexus names the version it was tested with.
- A meeting from Meety for every accepted call. The two devices get its link,
  which is checked and stored encrypted.
- A call ends by itself when its meeting is over, so nobody stays "in a call" after
  forgetting to hang up.
- Nexus Admin asks for the password again before something dangerous, such as
  deleting a user or creating a code for one.
- Event stream that tells clients when a call has changed. The web client
  reconnects by itself.
- Logs, traces and metrics with OpenTelemetry. Off unless a receiver is set.
- Container image with the server and both web applications, for `amd64` and
  `arm64`. It runs without root and with a read-only file system.
- Installation with Docker Compose: on your own computer, on an empty server with
  certificates from Let's Encrypt, or beside a Meety that runs already.
  `setup.sh` writes the settings, `verify.sh` checks everything with a whole
  call, `backup.sh` saves the database, and `nexus` runs commands.
- Only networks that are named as proxies may say where a request comes from
  (`Nexus:Proxy:TrustedNetworks`).
- Refusals of both APIs always say their type, also to requests that accept only an
  event stream.
- Documentation: guides for users, administrators and operators, for both APIs,
  and about security and privacy, with pictures, and an example client in Python.

### Known limitations

- Calls ring only while Nexus is open in a browser. There are no push messages,
  so a phone cannot be called while the browser is in the background.
- Meety asks for a name when a browser joins its first meeting. It does not know
  the name from Nexus yet.
- Until version 1.0.0 both APIs can still change. The changelog says so.
- Administrators sign in with a password only; there is no second factor. Keep
  Nexus Admin closed to the outside.
- The `arm64` image has not been tried on such a machine yet. It has the same
  application files as the one for `amd64`.

[Unreleased]: https://github.com/russlank/meety-nexus/compare/v0.5.1...HEAD
[0.5.1]: https://github.com/russlank/meety-nexus/compare/v0.5.0...v0.5.1
[0.5.0]: https://github.com/russlank/meety-nexus/compare/v0.4.8...v0.5.0
[0.4.8]: https://github.com/russlank/meety-nexus/compare/v0.4.7...v0.4.8
[0.4.7]: https://github.com/russlank/meety-nexus/compare/v0.4.6...v0.4.7
[0.4.6]: https://github.com/russlank/meety-nexus/compare/v0.4.5...v0.4.6
[0.4.5]: https://github.com/russlank/meety-nexus/compare/v0.4.4...v0.4.5
[0.4.4]: https://github.com/russlank/meety-nexus/compare/v0.4.3...v0.4.4
[0.4.3]: https://github.com/russlank/meety-nexus/compare/v0.4.2...v0.4.3
[0.4.2]: https://github.com/russlank/meety-nexus/compare/v0.4.1...v0.4.2
[0.4.1]: https://github.com/russlank/meety-nexus/compare/v0.4.0...v0.4.1
[0.4.0]: https://github.com/russlank/meety-nexus/compare/v0.1.0...v0.4.0
[0.1.0]: https://github.com/russlank/meety-nexus/releases/tag/v0.1.0
