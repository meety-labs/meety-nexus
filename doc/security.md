# Security and privacy

- [What is protected, and how](#what-is-protected-and-how)
- [What you have to do](#what-you-have-to-do)
- [Nexus Admin on the internet](#nexus-admin-on-the-internet)
- [What Nexus does not protect from](#what-nexus-does-not-protect-from)
- [Privacy](#privacy)
- [Report a vulnerability](#report-a-vulnerability)

## What is protected, and how

```mermaid
flowchart LR
    subgraph Internet
        U[Users]
        X[Strangers]
    end
    subgraph Server
        P[Reverse proxy, HTTPS]
        N["Nexus<br>port 8090"]
        AD["Nexus Admin<br>port 8091, normally not from outside"]
        SO["Socket for commands<br>only the server's user"]
        subgraph inner["Inner network, no way out"]
            D[(PostgreSQL)]
        end
        M[Meety]
    end
    U --> P --> N --> D
    X -- "limited attempts to sign in" --> P
    AD --> D
    SO --> D
    N -- "secret key" --> M
```

| Against | What Nexus does |
|---|---|
| Strangers | There is no open registration. Without a code from an administrator, an own device or a mail to a confirmed address, or an invitation from an administrator, nobody gets in |
| Guessed codes | 60 random bits, valid once and for a short time, 10 attempts a minute for each address |
| Stolen passwords of users | There are none. Each device has its own token with 256 random bits, and can be signed out alone |
| A stolen copy of the database | It has only hashes of codes, tokens and passwords, and no links to meetings: each device gets its own from Meety when it joins. Push subscriptions are encrypted with a key in the same database, so it protects them only when they alone are copied |
| Other web pages | The cookie cannot be read by scripts, and changes are accepted only from Nexus' own address. The pages load nothing from elsewhere and cannot be put into a frame |
| Users who want more | Nexus Admin has its own port, accounts and cookies. At the address for users the administration does not exist |
| Guessed passwords of administrators | At least 12 characters, few attempts, the port closed to the outside unless you open it, and the password again before something dangerous, such as creating a code for a user |
| Administrators who deny something | Every change leaves an audit record in the same step. Without a record, nothing changes |
| Meety's links in wrong hands | They go only to the two devices of a call, appear in no log of Nexus, and are deleted when the call ends. Nexus asks Meety with the key of the meeting in the address, so let no proxy between them write addresses to a log |
| Media credentials in wrong hands | They go to the same two devices under the same conditions, over the same connection, and are stored and logged nowhere. They let somebody into one meeting under one name, for about 5 minutes. They cannot be taken back, also not by signing out the device |
| A hole in Nexus | The container runs without root, without additional rights and with a read-only file system. The database is in a network without a way out |

Nexus gives up camera and microphone for its own pages. Only Meety uses them.

### Sign-in by e-mail

Off until you set `NEXUS_EMAIL_SIGN_IN=true`. Then **whoever can read the mailbox of a user can sign in as this
user**, as with most services. What limits it:

- Only confirmed addresses count, and those that an administrator has set.
- The answer is the same for every address, so nobody learns who has an account.
- A code works once and for 10 minutes. One address gets at most 6 mails with codes an hour, whoever asks.
- A code from a mail never replaces the one that an administrator has given out.
- When an address is changed or removed, the address from before gets a mail.
- The user sees every new device in the list of devices.
- Administrators cannot sign in to Nexus Admin by e-mail.

The connection to the mail server is encrypted unless you choose `None`.

### Invitations

Off until you set `NEXUS_INVITATIONS=true`. Then users can have Nexus mail the link of a planned meeting to
any address, from your mail server. What limits it:

- The text is fixed: the name of the user, the time and the link, with a calendar file. Users cannot add words.
- At most 10 addresses a meeting, and 50 mails to others per user in 24 hours (`NEXUS_INVITATIONS_PER_DAY`). A refused
  request does not count.
- Nexus keeps neither the meeting nor the addresses. The audit does not list them either.
- **A link cannot be withdrawn.** Whoever has it can enter from 15 minutes before the start until the end.

A user can still annoy strangers within these limits. Switch it on if you trust your users, and disable a user who
misuses it.

### Notifications

Off until you set `NEXUS_WEB_PUSH=true`. Then a user can let the push service of their browser's maker
(Google, Mozilla, Apple, Microsoft) wake a closed browser for calls and new messages.

- **The wake is empty.** It carries no name, no call and no link. The browser's service worker asks Nexus with
  the device's own cookie what has happened and shows the caller's name. The push service learns only when a
  device of your server is woken.
- For new messages the service worker asks for the sender's name and how many messages came in each
  conversation, never their text, file names or names of groups, and shows them on the device. Users can turn
  that off.
- A subscription stays with the browser after signing out if removing it fails. It never turns wakes on for the
  next person: the client registers it again only for a device that is registered already, or after that
  person's own choice.
- Nexus keeps only the address of the subscription, encrypted with a key in the database. Signing out a device
  removes it.
- It sends only to the push services above, over HTTPS, never to an address in your own network, and follows no
  redirect. A subscription that another user's device has is refused.
- Every wake is signed with `NEXUS_WEB_PUSH_PRIVATE_KEY`. Whoever has the key can send wakes to your users'
  browsers, empty ones only. Keep it secret, and make a new one if it gets out.

## What you have to do

1. **Keep Nexus Admin closed.** `NEXUS_ADMIN_BIND` stays `127.0.0.1`. If it needs
   [an address of its own](deployment.md#nexus-admin-at-its-own-address), let in only networks that you know.
   Otherwise read [the next part](#nexus-admin-on-the-internet).
   Other containers in the network of your proxy (`NEXUS_EDGE_NETWORK`) can reach this port too, and
   still need a password there. Let only containers that you trust join this network.
2. **Keep `.env` and the backups safe.** Only you should be able to read them.
3. **Name the network of your proxy** in `NEXUS_TRUSTED_PROXY_NETWORK`, as narrow
   as `verify.sh` says. A network that is too wide lets others pretend an address.
4. **Give codes to the right person.** Whoever has the code is that user.
5. **Update.** Follow the [releases](https://github.com/russlank/meety-nexus/releases).
   Update Docker, PostgreSQL, Traefik and Meety as well.
6. **Set `MEETY_CREATION_CODE`** if Meety can be reached from the internet. The preset `complete` does it.
7. **Know who may use Docker** on the server. They can do everything, without a password.

After something has happened: [After an incident](operations.md#after-an-incident).

## Nexus Admin on the internet

Nexus Admin can have a public address. Then strangers find it, because the names in certificates
are public, and they try names and passwords. **What somebody can do who gets in:** create a
code for any user and sign in as them, see who is in a call with whom, sign out everybody, and delete users. It needs the password
of one administrator, on one day.

| Nexus does | But |
|---|---|
| 10 attempts a minute for each address, and 20 for each name | Somebody with many addresses who knows a name can use up its attempts. Then this administrator cannot sign in either, until it stops. The commands on the server still work |
| The same answer and the same time for an unknown name and a wrong password | |
| At least 12 characters, stored only as a slow hash | It cannot know whether you use the same password elsewhere |
| A session ends after 30 minutes without use, and after 12 hours | |
| The password again before something dangerous | Whoever knows the password has it there as well |
| Failed attempts are in the audit records and in the log | Nobody is told by itself |
| | There is **no second factor**, and an unknown hole in the sign-in would be open to everybody |

So, in this order:

1. **Best: no address.** Use the [tunnel](admin-guide.md#open-nexus-admin).
2. **Good: an address only for your networks,** or only through your VPN. Strangers do not even see the sign-in page.
3. **For everybody** only if nothing else is possible, and then:
   - a password from a password manager, used nowhere else, for each administrator;
   - names that nobody guesses: not `root` or `admin`;
   - updates on the day they appear;
   - a look at the failed attempts in the [audit records](admin-guide.md#audit-records) every week;
   - if you can, a proxy that asks for a second factor in front of it.

Close it again at once if something is strange, and then see [After an incident](operations.md#after-an-incident).

## What Nexus does not protect from

- **Whoever controls the server** can read the database and change Nexus.
- **Administrators** can create a code for every user, after entering their password, and sign in with it as that user. The audit records
  say who created a code for whom, and the user sees the new device in their list. An administrator also sees who is
  in a call with whom at the moment, but not what they say.
- **A hole in Traefik** of this installation: it reads the socket of Docker, and whoever controls that
  controls the server. This is usual for Traefik. Keep it up to date.
- **Whoever has a device** that is signed in is that user. Lock your devices,
  and sign out lost ones.
- **People with an account** can find and call everybody on the same server. There is no
  way to block a single person; an administrator can disable an account.
- **Ending a call ends its meeting.** Hanging up, disabling a user, the time limit and an absent party end the
  call, and Nexus has Meety end the meeting for everybody in it, also after a restart. A signed-out device gets
  no admission any more.
- **A link to a meeting** works for everybody who has it, as always in Meety.
- **Sound and picture** are encrypted on their way to LiveKit and from there to
  the other person, but LiveKit itself could read them. This is about Meety: see
  [its security guide](https://github.com/russlank/meety/blob/main/doc/security.md).
- **Attacks with very many requests** must be stopped in front of Nexus.
- Administrators have **no second factor.** That is one more reason to keep Nexus Admin [away from the internet](#nexus-admin-on-the-internet).

## Privacy

Nexus stores what it needs for calls, in the PostgreSQL of your installation:

| Data | How long |
|---|---|
| Login name, display name | Until the user is deleted. A deleted account stays as an ID with the date of deletion and nothing personal, so that its messages keep an author |
| E-mail address, if there is one. Only the user and administrators see it | Until it is removed or the user is deleted |
| Picture, if there is one. Everybody who is signed in can see it | The same |
| Codes sent by e-mail: a hash, and the address | Until used, at most about an hour |
| Invitations: a hash of the code, the address it went to and a note of the administrator | 30 days after it was used, withdrawn or expired |
| Devices: name, when it signed in, last contact (to the hour) | Until the device is signed out |
| Push subscription of a device, if the user turned notifications on: its address, encrypted | Until turned off or the device is signed out |
| Personal list and settings | Until the user changes or is deleted |
| Messages: the text, who wrote it and when, who put which emoji on it, who is in the conversation and up to where they have read | Until the author deletes the message (then only that it was there), the conversation has no members left, or the author's account is deleted (then the messages stay, by Removed user) |
| Calls: who, whom, when, audio or video, how it ended | 30 days (`NEXUS_HISTORY_DAYS`). If both have cleared the call from their history, the names are removed earlier |
| Administrators: name, a hash of the password, sessions | Until the administrator is removed; sessions at most 12 hours |
| Audit records: who did what to whom, with IDs | 365 days (`NEXUS_AUDIT_DAYS`) |
| Log of the server: IDs of users, devices and calls with times, without names | Docker keeps the last 30 MB |
| Which meeting a call has (its occurrence at Meety, no link) | Until the call ends |
| Backups | As long as you keep them |

**Not stored:** what people say or show, how long they talked, whether they
opened the meeting, addresses of their computers, phone numbers, who was connected when, and meetings that users create without a call,
planned or not, with the addresses they are mailed to.

**Messages** are stored as they are written, without end-to-end encryption: whoever can read the database or its
backups can read them. Nexus shows them only to the members of the conversation, also not in Nexus Admin, and writes
neither text nor names of conversations to its log. Switch them off with `NEXUS_MESSAGES=false` if that is not
acceptable for your users. That somebody is typing is passed on to the other members at once, with IDs only, and not
stored.

**Files** in messages are kept as they were uploaded, except that the server removes the location (the GPS part of EXIF,
and XMP) from JPEG, PNG and WebP pictures of users who have not switched that off. New accounts begin with the default
set in Nexus Admin; HEIC photos and videos keep theirs. They are in the volume `files`, without encryption, and their names in the
database: whoever can read the volume, the database or their backups can read them. Only members who see the message
can download a file, and its uploader before it is sent. Files come as downloads; only PNG, JPEG, GIF and WebP pictures
and sound and video that browsers play are shown in the page, and nothing in a file can run there. A file is deleted
with its message or conversation, or when its author removes it in an edit, within a minute; files never sent go after a
day. Objects in the store that the database does not know, as after restoring an older database, are set aside for 30
days instead of deleted, and stay in backups of the volume until then. Switch files off with `NEXUS_ATTACHMENTS=false`.

**Who is connected** is known only in memory. People see it of each other if both have saved the other one, and each user can hide it.

**Mails** contain a code or a notice and the address of Nexus. A meeting by mail also contains the display name of
the user who planned it, the times and the link. Your mail server sees them.

**Gravatar** is off until you set `NEXUS_GRAVATAR=true`. Then, when a user presses the button, this server asks gravatar.com once with
the hash of the confirmed address of this user. Gravatar learns that hash and the address of your server, and nothing about who looks at the picture.

**Addresses of callers** are used in memory to limit attempts to sign in. They are in no log
of Nexus. The Traefik of this installation writes no access log; another proxy may do it.

**Nothing is sent to others.** The pages use no foreign fonts, scripts or
counters, and Nexus sends nothing to its makers. It talks only to your database, your
Meety, a receiver for logs if you name one, and, with [notifications](#notifications), the push services
of the browsers, with empty wakes. Traefik asks Let's Encrypt for certificates; their names
then appear in a public list.

**Deleting a user** removes the name, devices, list and settings at once. Others keep
their calls and the messages of the user, without the name; the reactions of the user go. A group whose last owner
was the user gets all its remaining members as owners. A conversation that has nobody left goes, with its messages
and files. Audit records and the log keep the ID, which then leads to nobody.
Old backups still have the name: delete them in time.

**If you run Nexus for others,** you are the one who answers for these data. Tell
your users what is stored and for how long. This table can be the beginning.

## Report a vulnerability

Please not in public: see [SECURITY.md](../SECURITY.md).
