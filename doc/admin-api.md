# Admin API

For people who want to understand how Nexus Admin works, or to automate what
an administrator does.

- [Which way to use](#which-way-to-use)
- [Signing in](#signing-in)
- [Everyday work](#everyday-work)
- [All requests](#all-requests)
- [Problems](#problems)
- [Examples](#examples)

The exact description for tools is
[admin-openapi-v1.json](api/admin-openapi-v1.json) (OpenAPI 3.1). Making calls
is another API: [Client API](client-api.md).

## Which way to use

```mermaid
flowchart LR
    P[Person in a browser] --> A[Nexus Admin]
    S[Script on the server] --> C["./nexus …"]
    A -- "port 8091, cookie" --> API["Admin API /admin/v1"]
    C -- "local socket, no sign-in" --> API
    API --> D[(PostgreSQL)]
    X[Address for users, port 8090] -. "404" .-x API
```

| You want to | Use |
|---|---|
| Do something by hand | [Nexus Admin](admin-guide.md) |
| Write a script on the server | [The commands](operations.md#commands). They need no password, because only the server's own user can open the socket. They end with 0 or 1 |
| Build another user interface | This API |

The Admin API exists only at the address of Nexus Admin
(`NEXUS_ADMIN_URL`). At the address for users it answers like any unknown path.

Before Nexus 1.0.0 this API can change with every release; the
[changelog](../CHANGELOG.md) says so.

**There are no keys for programs,** and that is intended: a key that
can do everything would be the most valuable secret of the installation. A
program on another machine can run the commands through SSH.

## Signing in

An administrator has a name and a password, and nothing to do with the users:
they cannot call anybody. Administrators are created only on the
[command line](operations.md#commands).

```mermaid
sequenceDiagram
    participant O as Operator on the server
    participant N as Nexus
    participant B as Browser
    O->>N: ./nexus admin create root
    N-->>O: Link, valid for 30 minutes
    O->>B: Opens the link
    B->>N: POST /setup (code, new password)
    N-->>B: Cookie: the session
    Note over B,N: Later
    B->>N: POST /session (name, password)
    N-->>B: Cookie
    B->>N: DELETE /users/{id}
    N-->>B: 403 confirmation-required
    B->>N: POST /session/confirmation (password)
    N-->>B: 204
    B->>N: DELETE /users/{id}
    N-->>B: 204
```

| Rule | |
|---|---|
| Cookie | `__Host-nexus-admin`. Scripts cannot read it, and browsers send it only to this address |
| `Origin` | Every request that changes something must name exactly the address of Nexus Admin. Otherwise `403 foreign-origin` |
| End of a session | After 30 minutes without a person, and 12 hours after signing in at the latest |
| `Nexus-Session-Ends` | In every answer: when the session ends if nobody does anything |
| `Nexus-By-Person` | Send this header, with any value, when a person has caused the request. Only then the session goes on. Do not send it with requests that a timer makes |
| Password again | Needed before deleting a user, changing the password, "sign out everybody" and cleaning up, if it was not entered in the last 10 minutes |

## Everyday work

Letting somebody in takes two requests:

```mermaid
sequenceDiagram
    participant A as Administrator
    participant N as Nexus
    participant U as New user
    A->>N: POST /users (loginName, displayName)
    N-->>A: id
    A->>N: POST /users/{id}/code
    N-->>A: code, url, expiresAt
    A->>U: Gives them the code or the link, in person or by phone
    U->>N: Signs in with it
    A->>N: GET /users/{id}/devices
    N-->>A: The new device
```

The code appears only in that answer. Nexus keeps a hash of it, so nobody can
look it up later: create a new one instead.

Or let people make their own account with an **invitation**: `POST /invitations`
answers with a `code`, a `url` and the link as a QR code (`qrCode`, a PNG picture as a
`data:` URL). With an `email` Nexus sends the link and the QR code there itself. The person
opens the link, chooses a login name and is signed in. Each invitation makes one account.

## All requests

The addresses begin with `/admin/v1`.

### Session

| Request | Body → answer | Problems |
|---|---|---|
| `POST /setup` | `code` from the link, `password` (12 to 128 characters) → `201` `name`, and the cookie | `code-not-valid`, `invalid-password` |
| `POST /session` | `name`, `password` → `201` `name`, and the cookie | `wrong-password` |
| `GET /session` | → `name` | |
| `DELETE /session` | → `204`. Signs out | |
| `POST /session/confirmation` | `password` → `204`. Good for 10 minutes | `wrong-password` |
| `PUT /me/password` | `password` → `204`. Ends the other sessions of this administrator | `invalid-password`, `confirmation-required` |

An unknown name and a wrong password get the same answer. 10 attempts a minute
are allowed for each address, and 20 for each name.

### Users

| Request | Body → answer | Problems |
|---|---|---|
| `GET /users` | → `users`, `more`. By login name, 50 at a time. `search`: a part of a name, `loginName`: exactly this one, `after`: continue after this login name | `invalid-search` |
| `POST /users` | `loginName`, optional `displayName`, `email` → `201` the user | `invalid-name`, `login-name-taken`, `invalid-email`, `email-taken` |
| `GET /users/{id}` | → the user | `user-not-found` |
| `PATCH /users/{id}` | Any of `loginName`, `displayName`, `disabled`, `email` → the user. An empty `email` removes the address | `invalid-name`, `login-name-taken`, `invalid-email`, `email-taken`, `confirmation-required`, `user-not-found` |
| `DELETE /users/{id}` | → `204` | `confirmation-required`, `user-not-found` |
| `POST /users/{id}/code` | → `201` `code`, `url`, `expiresAt` | `confirmation-required`, `user-disabled`, `user-not-found` |
| `DELETE /users/{id}/code` | → `204`. The unused code stops working | `user-not-found` |
| `GET /users/{id}/picture/{version}` | → the picture as a file. `version` is `picture` of the user | `picture-not-found` |
| `DELETE /users/{id}/picture` | → `204` | `user-not-found` |
| `GET /users/{id}/devices` | → `devices`: `id`, `name`, `enrolledAt`, `lastContactAt`, `connected` | `user-not-found` |
| `DELETE /users/{id}/devices` | → `removed`: how many were signed out | `user-not-found` |
| `DELETE /users/{id}/devices/{deviceId}` | → `204` | `device-not-found`, `user-not-found` |

A user looks like this:

```json
{
  "id": "f14422bb-3803-4eca-9af0-66d543f1f7a7",
  "loginName": "carla",
  "displayName": "Carla Rossi",
  "disabled": false,
  "createdAt": "2026-12-11T06:37:25.918+00:00",
  "devices": 2,
  "connected": 1,
  "codeExpiresAt": null,
  "email": "carla@example.com",
  "picture": null
}
```

- A login name has 2 to 32 characters: `A`–`Z`, `a`–`z`, `0`–`9`, `.`, `_`,
  `-`, beginning with a letter or digit. Upper and lower case do not make a
  difference. A display name has 1 to 64 visible characters.
- **An address** that an administrator sets counts as confirmed. If sign-in by e-mail is on, whoever has that mailbox can
  sign in as the user, so changing it needs the password again. The address from before gets a mail.
- **Disabling** ends the present call, signs out all devices and withdraws the
  code, in one change. Enabling brings back neither devices nor code.
- **Deleting** also removes the directory, the settings, the name, the login
  name, the e-mail address and the picture. The account stays as a removed user
  without any of it, so that its messages keep an author; it is not listed and
  `status` counts it. Others keep their calls with this person, without a name.
  It cannot be undone.
- Signing out a device also withdraws the unused code.

### Invitations

| Request | Body → answer | Problems |
|---|---|---|
| `GET /invitations` | → `invitations` (the newest 200; each with `id`, `state`, `createdAt`, `expiresAt`, `email`, `note`, and once used `usedAt`, `userId`, `loginName`, or once withdrawn `withdrawnAt`), `defaultHours`, `longestHours`, `mail`: whether they can be sent | |
| `POST /invitations` | Optional `expiresAt`, `email`, `note` → `201` `invitation`, `code`, `url`, `qrCode` | `invalid-expiry`, `invalid-email`, `invalid-name`, `email-taken`, `switched-off`, `too-many-requests`, `confirmation-required` |
| `DELETE /invitations/{id}` | → `204`. The link stops working; repeating it changes nothing | `invitation-not-found`, `invitation-used` |

- **Validity:** without `expiresAt` it is `Nexus:Accounts:InvitationHours` (72 hours by default).
  An end you choose lies between 15 minutes and 30 days from now.
- **By mail:** the mail has the link, the code and the QR code as `invitation.png`. It goes out after the
  answer; delivery problems show in `GET /status`. A new invitation to the same address withdraws the open
  one. An address that a user has already is refused. The account gets the address, and it counts as
  confirmed: the link was sent there. Should somebody else have it by then, the account begins without one.
- **`note`** (1 to 64 characters) says whom it is for. Only administrators see it.
- **`state`** is `open`, `used` (with `userId` and `loginName` of the account), `expired` or `withdrawn`.
  Used, withdrawn and expired invitations stay in the list for 30 days.
- Like codes, the code appears only in the answer. Lost it? Withdraw the invitation and create a new one.
  `POST /recovery/revoke-all` withdraws all open invitations too.

### State and audit records

| Request | Answer | Problems |
|---|---|---|
| `GET /status` | `server`, `database`, `accounts` (`users`, `disabledUsers`, `devices`, `connectedDevices`, `removedUsers`: deleted accounts kept without anything personal, so that their messages keep an author), `calls` (`current` with `id`, `caller` and `recipient` (display names), `type`, `state`, `startedAt`; `currentCount`, `lastDay`, `lastWeek`), `meety`, `mail`, `conversations` (`groups`, `direct`, and `groupsWithoutOwner` and `withoutMembers`: left by accounts deleted before 0.5.0). A part that is `null` could not be determined | |
| `POST /mail/test` | `address` → `failure`: why the mail server has not taken the mail, or `null` | `invalid-email`, `switched-off` |
| `GET /audit` | `records`, `more`. The newest first, 50 at a time. `from`, `to`, `action`, `user` choose, `before` continues with older ones | `invalid-search` |

```json
{
  "server": { "version": "0.5.0", "commit": "d3b54d1bb9", "startedAt": "2026-12-11T06:36:19.574+00:00", "ready": true,
    "processorPercent": 0.4, "memoryBytes": 213561344, "memoryLimitBytes": null, "openStreams": 2 },
  "database": { "answerMilliseconds": 0.3, "version": "18.7", "sizeBytes": 8992447,
    "connections": 3, "maxConnections": 100, "checkedAt": "2026-12-11T06:37:26.027+00:00" },
  "accounts": { "users": 2, "disabledUsers": 1, "devices": 2, "connectedDevices": 2 },
  "calls": { "current": [], "currentCount": 0,
    "lastDay": [{ "outcome": "ended", "count": 1 }], "lastWeek": [{ "outcome": "ended", "count": 1 }] },
  "meety": { "reachable": true, "integrationApi": true, "version": "0.5.0", "updateTo": null,
    "checkedAt": "2026-12-11T06:37:26.034+00:00",
    "lastRequest": { "at": "2026-12-11T06:36:58.412+00:00", "result": "created" } },
  "mail": { "on": true, "lastSentAt": "2026-12-11T06:30:02.118+00:00", "lastFailure": null }
}
```

An audit record has only IDs inside Nexus; the names in the answer are those of today:

```json
{
  "id": 12, "at": "2026-12-11T06:37:25.981+00:00", "action": "disableUser",
  "succeeded": true, "local": false,
  "administratorId": "e0008451-90e3-4d0e-ba6c-887eb1da2820", "administratorName": "operator",
  "userId": "f14422bb-3803-4eca-9af0-66d543f1f7a7", "userName": "carla",
  "subjectId": null, "subjectName": null, "count": null
}
```

`local` means: done on the command line. `subjectId` is the device or the
administrator that it is about.

### After an incident

| Request | Answer | Problems |
|---|---|---|
| `POST /recovery/revoke-all` | `users`, `devices`: how many were signed out, `invitations`: how many were withdrawn. Also withdraws all codes and ends all calls | `confirmation-required` |
| `GET /recovery/cleanup` | `before`, `calls`, `meetingsReady`, `codes` (with open invitations), `sessions`, `requests`: what cleaning up would remove | |
| `POST /recovery/cleanup` | The same, for what was really removed | `confirmation-required` |

When to use them: [After an incident](operations.md#after-an-incident).

### Files in messages

| Request | Answer | Problems |
|---|---|---|
| `GET /files` | `enabled`, `available`, `problem`, `space` (`freeBytes`, `totalBytes`), `states` (`state`, `count`, `bytes`), `unchecked` and `oldestCheckAt` (verification), `quarantine` (`count`, `bytes`, `oldestAt`), `sweep` (`pausedSince`, `sweptAt`, `last`: `listed`, `orphans`, `moved`, `tripped`), `topUsers` (`userId`, `loginName`, `displayName`, `files`, `bytes`), `settings` (`maxFileBytes`, `quotaPerUserBytes`, `graceHours`, `quarantineDays`, `verifyDays`: every file is checked within so many days). Never names or content of files | |
| `POST /files/verify` | `lostOnly` → `202` a [job](#jobs) whose `verify` is `checked`, `lost`, `found`. Missing bytes make a file lost, bytes that are back make it ready | `job-running`, `files-unavailable` |
| `POST /files/sweep` | `dryRun`, `force` → `202` a [job](#jobs) whose `sweep` is `listed`, `orphans`, `moved`, `tripped`. Sets aside objects without a record, older than `graceHours`; with more than 1,000 or 5% of the store nothing moves without `force`. An object that got its record meanwhile stays | `confirmation-required` (not for a dry run), `job-running`, `files-unavailable` |
| `GET /jobs/{id}` | → the job as it stands | `job-not-found` |
| `POST /files/quarantine/restore` | `restored`, `found`: objects put back, and lost files ready again | `files-unavailable` |
| `POST /files/quarantine/empty` | `deleted`. Otherwise objects go after `quarantineDays` | `confirmation-required`, `files-unavailable` |

#### Jobs

Checking and sweeping the files can take long, so they run after the request as a job: `id`, `kind`, `state`
(`running`, `done` or `failed`), `processed` (files checked, or objects listed and then moved), `startedAt`, `endedAt`,
and the outcome when done. Follow it at `Location` until it is no longer `running`. One of each kind runs at a time. The
last 20 stay for an hour. Jobs live in the memory of the server: a restart ends a running job as `failed` and forgets the
others. The audit has the start (`verifyFiles`, `sweepFiles`) and the end (`jobDone` with how many, or `jobFailed`); a
dry run has neither. The command line waits for the job.

How they work together: [Files](operations.md#files-in-messages).

### Defaults

| Request | Answer | Problems |
|---|---|---|
| `GET /settings` | `newUsersRemovePhotoLocation` | |
| `PUT /settings` | `newUsersRemovePhotoLocation` → the same. For accounts made from now on; recorded as `changeSettings` when it changes | |

Creating, resetting and removing administrators, and new encryption keys, exist
only on the command line. They are not part of this API.

## Problems

The format is the one of the [Client API](client-api.md#problems). Decide by
`type`, never by `title`.

| `type` after `urn:meety-nexus:` | Status | Meaning |
|---|---|---|
| `sign-in-required` | 401 | No session, or it has ended |
| `wrong-password` | 400 | Name or password is wrong |
| `invalid-password` | 400 | A password has 12 to 128 characters |
| `code-not-valid` | 400 | The link to set a password is used, replaced or expired |
| `confirmation-required` | 403 | Ask for the password, send it to `/session/confirmation`, then repeat the request |
| `foreign-origin` | 403 | `Origin` is missing, or is not the address of Nexus Admin |
| `invalid-name` | 400 | See the rules for names above |
| `login-name-taken` | 409 | Another user has this login name |
| `user-not-found`, `device-not-found` | 404 | |
| `invalid-email` | 400 | Not an e-mail address like `name@example.com` |
| `email-taken` | 409 | Another user has this address |
| `picture-not-found` | 404 | None, or not this version any more |
| `switched-off` | 403 | No mail server is set, so nothing can be sent |
| `files-unavailable` | 503 | The file store cannot be used; `GET /files` says why |
| `job-running` | 409 | One of this kind runs already; `job` is that one |
| `job-not-found` | 404 | No such job, or it ended over an hour ago |
| `user-disabled` | 409 | Enable the user first |
| `invalid-expiry` | 400 | An invitation ends between 15 minutes and 30 days from now |
| `invitation-not-found` | 404 | No such invitation, or housekeeping has deleted it |
| `invitation-used` | 409 | An account was made with it. Disable or delete the user instead |
| `invalid-search` | 400 | Too long, or no such action |
| `too-many-requests` | 429 | Wait as long as `Retry-After` says |
| `busy`, `unavailable` | 503 | Nothing was changed. Try again |
| `result-unknown` | 503 | It is not known whether the change was saved. Look before you try again |

`administrator-not-found` and `administration-off` appear only on the command
line.

## Examples

With curl, on the server. `jar` keeps the cookie: delete it afterwards.

```bash
admin=http://127.0.0.1:8091
request() { curl -s -b jar -c jar -H "Origin: $admin" -H "Content-Type: application/json" "$@"; }

request -X POST $admin/admin/v1/session -d '{"name":"root","password":"…"}'
request "$admin/admin/v1/users?search=car"
request -X POST $admin/admin/v1/users -d '{"loginName":"carla","displayName":"Carla Rossi"}'
request -X DELETE $admin/admin/v1/session; rm jar
```

Many users at once are easier with the commands. From a file with a login name and
a name in each line (`carla Carla Rossi`):

```bash
while read -r login name <&3; do
  ./nexus user create "$login" --name "$name"
  ./nexus code create "$login"
done 3< people.txt
```
