# Guide to Nexus Admin

Nexus Admin is the page for the people who run a Nexus server: they let users
in and out, and see how the server is doing. It has its own address and its own
accounts. Administrators cannot call anybody with them, and users never become
administrators.

- [Open Nexus Admin](#open-nexus-admin)
- [The first administrator](#the-first-administrator)
- [Let somebody in](#let-somebody-in)
- [Change, disable and delete users](#change-disable-and-delete-users)
- [Overview](#overview)
- [Files](#files)
- [Audit records](#audit-records)
- [Recovery](#recovery)
- [Your session and your password](#your-session-and-your-password)

## Open Nexus Admin

For safety it can normally be reached only from the server itself. From your
computer, open a tunnel and leave it open:

```bash
ssh -L 8091:127.0.0.1:8091 you@nexus.example.com
```

Then open `http://127.0.0.1:8091` in a browser on your computer. Use Chrome,
Edge or Firefox; Safari keeps the sign-in only with HTTPS.

```mermaid
flowchart LR
    B["Browser on your computer<br>http://127.0.0.1:8091"] -- SSH --> S
    subgraph S[Server]
        P["127.0.0.1:8091"] --> N[Nexus]
    end
    I[Internet] -. "no way in" .-x P
```

It can also have an address of its own, for example
`https://nexus-admin.example.com`: see
[Nexus Admin at its own address](deployment.md#nexus-admin-at-its-own-address). Then open that one, without a tunnel.

## The first administrator

On the server, in the folder of the installation:

```bash
./nexus admin create root
```

It shows a link that works once, for 30 minutes. Open it and choose a password
of 12 to 128 characters:

<img src="images/admin-setup.png" width="640" alt="Setting the password of a new administrator">

Create one administrator for each person, so that the records say who did what.
If somebody has lost their password: `./nexus admin reset <name>`.

## Let somebody in

1. Open **Users**, and create the user under **New user**. The login name is
   unique and short; the display name is what others see. The e-mail address is optional.

   <img src="images/admin-users.png" width="640" alt="The list of users, and creating a new one">

2. Press **Create code**. If you have not entered your password in the last 10 minutes, Nexus Admin asks for it:
   whoever has a code can sign in as this user.

   <img src="images/admin-code.png" width="640" alt="A one-time code for a user">

3. Give the code or the link to the person. Whoever has it can sign in as this
   user, so use a way that you trust: in person, by phone, or a message that only
   they read.

The code is shown only once and is valid for 24 hours. If it is lost, press
**Replace code**; the earlier one stops working. The person can add further
devices without you.

If the server [sends mail](deployment.md#mail) and allows sign-in by e-mail, a user with an address
needs no code from you: they get it on the sign-in page. Enter only addresses that belong to the person. An address
that you enter counts as confirmed.

### Or send an invitation

With an invitation the person creates the account themselves and chooses their login name.

1. Open **Invitations**. Under **New invitation**, enter an e-mail address if Nexus should send it, and a
   note that tells you whom it is for. Choose how long it is valid: by default 3 days, at most 30 days, or
   **Until…** a date and time.
2. Press **Create** (or **Create and send** with an address). Nexus Admin asks for your password if you have
   not entered it in the last 10 minutes.
3. Copy the link, show the QR code to be scanned, or download it as a picture. The mail has the link, the
   code and the QR code.

   <img src="images/admin-invitation.png" width="640" alt="A new invitation: its link and QR code">

The link and the QR code are shown only once. An invitation makes one account. Whoever opens it first gets
that account, so pass it on as you would a code. The account gets the address that the invitation went to.

The list shows what became of each invitation: open, used (by which account), expired or withdrawn.
**Withdraw** stops an open one. A new invitation to the same address withdraws the earlier one.

## Change, disable and delete users

Click on the login name of a user:

<img src="images/admin-user.png" width="640" alt="The page of a user with name, e-mail address, picture, code, devices and account">

| You want to | Do this | What happens |
|---|---|---|
| Change a name | Edit it and press **Save** | Everybody sees the new display name |
| Set, change or remove the e-mail address | Edit it under **E-mail** and press **Save** | The address from before gets a mail. Codes that were sent there stop working |
| Remove a picture that does not belong there | **Remove** under **Picture** | Everybody sees the initials again |
| Lock out a lost phone | **Sign out** beside the device | At once. An unused code stops working too |
| Lock out a person for some time | **Disable** | All devices are signed out, a present call ends, nobody finds them any more |
| Let them in again | **Enable**, then **Create code** | Their directory, history and settings are still there, their devices are not |
| Remove a person for good | **Delete** | Everything personal is deleted: name, login name, e-mail, picture, devices, settings, personal list. Others keep their messages with them, shown as Removed user, and their calls without a name. In groups that this person owned alone, all other members become owners. The login name is free again. **It cannot be undone** |

Under **New users** on **Users**, **Remove location from photos** sets what new accounts begin with. Users can change
it in their own settings; existing accounts keep their choice.

Signing out a device, disabling and deleting are asked for twice. For deleting,
Nexus also wants your password, as for changing the e-mail address, if you have not entered it in the last 10 minutes.

## Overview

<img src="images/admin-overview.png" width="700" alt="The overview: Nexus, database, Meety, mail, users, calls">

It refreshes itself every few seconds.

| Part | Look at it when |
|---|---|
| Nexus | "Not ready": the database is away, or another server uses it. See [Problems](deployment.md#problems) |
| Database | The answer time grows, or the connections come near the limit |
| Meety | "Does not answer", or the integration API is off: calls can be accepted, but there is no meeting. "Too old": update Meety, see [Which Meety](deployment.md#which-meety) |
| Mail | Somebody misses a code. It says why the mail server does not take mails. **Send** a test mail after changing settings |
| Calls now | Before you stop the server, and when somebody says that they are stuck "in a call" |
| Calls that are over | Many "Not reachable": people have no page open. Many "No meeting": look at Meety |

A part that cannot be determined says "not available" and does not hide the others. Nexus does
not know who is in a meeting, or how good sound and picture are.

## Files

<img src="images/admin-files.png" width="700" alt="Files: the store, how many files are in each state, the checks, and who takes the most room">

The store of the files that people send in messages: its room, how many files it has and in which state, when they
were checked, and who takes the most room. Every hour Nexus checks a share of the files, so that all are checked within
a week; a file whose bytes are gone is shown greyed in its message.

- **Check files** checks all now, or only the lost ones, for example after putting back a backup of the files.
- **Unknown files** are in the store but not in the database, as after restoring an older database. Once a day Nexus
  sets them aside, after a day of grace. If there are very many, it stops and waits for you: **Count** them first, then
  **Set aside**.
- **Set aside** files stay 30 days, then they are deleted. **Put back** returns them; **Delete now** frees the room at
  once.

After a [cleanup](#recovery), setting aside waits until you start it here. The commands are in the
[operations guide](operations.md#files-in-messages).

## Audit records

<img src="images/admin-audit.png" width="700" alt="Audit records with filters">

Everything that administrators do is recorded, also what was done on the command
line, and attempts to sign in that failed. Choose an action or a time; the page
of a user leads to the records about them.

Records stay for 365 days (`NEXUS_AUDIT_DAYS`). They contain no codes and no
passwords, and after deleting a user not their name either. Nobody can change
them in Nexus Admin.

## Recovery

<img src="images/admin-recovery.png" width="640" alt="Sign out everybody, and cleaning up after a restore">

Two buttons for bad days. Read
[After an incident](operations.md#after-an-incident) and
[Restore](operations.md#restore) first: they say what else has to be done.

- **Sign out everybody** if somebody may have stolen sign-ins, for example with
  a copy of the database. Everybody needs a new code afterwards.
- **Clean up after a restore** removes old calls and codes that a backup
  brought back.

## Your session and your password

- You are signed out after 30 minutes without a click or a key, and after 12
  hours in any case. The page warns you two minutes before.
- Change your password under **My account**. Your other sessions end.
- Sign out when you have finished.
- Do you need the same again and again? There are
  [commands](operations.md#commands) for everything on this page, and an
  [API](admin-api.md).
