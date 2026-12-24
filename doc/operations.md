# Operations

Everything after the [installation](deployment.md). All commands run in the
folder of the installation, `deploy/compose`.

- [What to do regularly](#what-to-do-regularly)
- [Commands](#commands)
- [Back up](#back-up)
- [Restore](#restore)
- [After an incident](#after-an-incident)
- [Is it running?](#is-it-running)
- [Logs, traces and metrics](#logs-traces-and-metrics)
- [Exit codes](#exit-codes)
- [Change the password of the database](#change-the-password-of-the-database)
- [A newer PostgreSQL](#a-newer-postgresql)
- [Remove Nexus](#remove-nexus)

## What to do regularly

| When | What |
|---|---|
| Every night | [Back up](#back-up), by itself, with a copy on another machine |
| After every change | `./verify.sh` |
| Every month | Look for a new version, and [update](deployment.md#update) |
| Twice a year | [Restore](#restore) a backup on another machine, to see that it works, and open a file in a message |
| When Nexus Admin shows files lost or set aside | [Files in messages](#files-in-messages) |
| When somebody leaves | Disable or delete the user |

## Commands

`./nexus` runs a command in the container of the server:

```console
$ ./nexus status
Nexus     0.5.0 (d3b54d1bb9), since 2026-12-11 06:36 UTC, ready
Database  PostgreSQL 18.7, 8 MB, 3 of 100 connections
Accounts  2 users, 0 disabled, 2 devices, 1 connected
Calls     0 now, 2 in the last 24 hours
Meety     answers, version 0.5.0, integration API on
Mail      last sent 2026-12-11 06:30 UTC
```

**Users**

| Command | Effect |
|---|---|
| `user create <login name> [--name <display name>] [--email <address>]` | Creates a user |
| `user list [<part of a name>]` | Users with their devices |
| `user edit <login name> [--login <new>] [--name <new>] [--email <address>]` | Changes a user. `--email ""` removes the address |
| `user disable <login name>` | Signs out all devices, withdraws the code and ends the present call. Nobody finds the user any more |
| `user enable <login name>` | The user exists again, without devices. Create a code next |
| `user delete <login name> --yes` | Removes everything personal of the user; their messages stay as Removed user. Without `--yes` it only says what it would do |
| `code create <login name>` | Shows a new one-time code. Earlier codes of this user stop working |
| `code withdraw <login name>` | The unused code stops working |
| `invitation create [--email <address>] [--hours <hours>] [--note <whom it is for>]` | Shows an invitation to make an account, by default valid for 72 hours. With an address Nexus mails it there |
| `invitation list` | The invitations of the last 30 days, with what became of them |
| `invitation withdraw <invitation ID>` | The invitation stops working |
| `device list <login name>` | Devices with their IDs and last contact |
| `device remove <login name> <device ID>` or `--all` | Signs out one device or all, and withdraws the unused code |

**Administrators**

| Command | Effect |
|---|---|
| `admin create <name>` | Creates an administrator and shows a link to set the password. It is valid for 30 minutes |
| `admin list` | Administrators |
| `admin reset <name>` | Ends the sessions and the password, and shows a new link |
| `admin remove <name>` | Removes an administrator |

**The installation**

| Command | Effect |
|---|---|
| `status` | State of the server, the database, calls, Meety, mail and conversations. It names groups without owner and conversations without members that accounts deleted before 0.5.0 left behind |
| `mail test <address>` | Sends a test mail now, and says what is wrong if the mail server does not take it |
| `revoke-all --yes` | Signs out all devices of all users, withdraws all codes and invitations, and ends all calls |
| `cleanup [--yes]` | After restoring a backup: shows, or removes, temporary data from before the last start |
| `keys renew --yes` | New encryption keys. Calls go on |
| `help` | This list |

**Files in messages** ([how the checks work](#files-in-messages))

| Command | Effect |
|---|---|
| `files` | The store and its room, files by state, the checks, the quarantine, and the users with the most bytes |
| `files verify [--lost]` | Checks every file in the store now, or only the lost ones |
| `files sweep [--yes [--force]]` | Shows, or with `--yes` sets aside, objects in the store that no file has. `--force` when there are many |
| `files quarantine restore` | Puts back what is set aside |
| `files quarantine empty --yes` | Deletes what is set aside, now |

They ask the running server, so the same rules and records apply as in Nexus
Admin. They end with 0, or with 1 and a message. Anybody who may use Docker on the server
may use them.

One more command works only while no server is running, and is needed only with
[separate accounts](deployment.md#an-account-that-cannot-change-tables) for the database: `migrate` updates the
tables and stops.

## Back up

Three things belong to a backup: **the database, the files of messages and `.env`**. Without the
passwords and keys in `.env` you can restore, but have to repair it by hand.

```bash
./backup.sh
```

It saves them as one set, `backups/<time>/`, while Nexus goes on: `nexus.dump`, `files.tar`, `nexus.env`, and a
`manifest` with the image and the checksums. The set appears only when it is complete and checked. A run that fails,
is cut off or starts while another one runs leaves the sets before it as they were. The files come after the
database, so every file that the database knows is in the same set, or was deleted meanwhile.

It keeps the last 14 sets. The 3 newest keep their files; older ones keep only the database and `.env`, since files
can take much room. Such a set brings back the messages of its time, but the files of that time only if the volume
still has them; the others show as lost.

**A nightly run is part of every installation.** In `crontab -e`:

```
20 3 * * * /opt/meety-nexus/deploy/compose/backup.sh >>/var/log/nexus-backup.log 2>&1
```

Sets of versions before 0.5.0 are single files such as `backups/2026-12-11-0320.dump`. `backup.sh` leaves them
alone: delete them when you no longer need them.

- **Copy the folder to another machine.** A backup on the same disk does not
  survive the disk.
- **Keep it safe.** It contains everybody's names, who called whom, and
  secrets. It does not contain codes and tokens, only hashes of them.
- Delete old copies: data that a user has deleted stay in them.
- With a PostgreSQL of your own, use its tools.

Meety needs no backup. If you lose its volume, people type their names again.

## Restore

```mermaid
flowchart TD
    A["1. Read the backup into a new database<br>Nexus still runs"] --> B{"Without an error?"}
    B -- no --> C[Take an older backup] --> A
    B -- yes --> D["2. Stop Nexus, exchange the names<br>of the two databases"]
    D --> E["3. Start Nexus"]
    E --> F["4. cleanup, verify.sh"]
    F --> G["5. Lock out again what was<br>locked out after the backup"]
    G --> H["6. Delete the old database, some days later"]
```

```bash
set=backups/2026-12-11-032000
./backup.sh check "$set"   # Refuses a set that is incomplete, changed or mixed.

# 1. Into a new database
docker compose exec -T database createdb -U nexus nexus_restored
docker compose exec -T database pg_restore -U nexus -d nexus_restored --exit-on-error < "$set/nexus.dump"

# 2. Exchange them
docker compose stop nexus
docker compose exec -T database psql -U nexus -d postgres \
  -c 'ALTER DATABASE nexus RENAME TO nexus_before_restore' \
  -c 'ALTER DATABASE nexus_restored RENAME TO nexus'

# 3. and 4.
docker compose up -d --wait
./nexus cleanup --yes
./verify.sh

# 6. When everything is right
docker compose exec -T database dropdb -U nexus nexus_before_restore
```

**The files** go back after step 2, while Nexus is stopped. The volume is the one
that `docker volume ls` shows as `<installation>_files`:

```bash
# The image of Nexus has no shell, so a small one does it.
docker run --rm -v meety-nexus_files:/restore -v "$PWD/$set:/set:ro" busybox sh -c \
  'rm -rf /restore/* && tar -xf /set/files.tar -C /tmp && cp -a /tmp/files/. /restore/ && chown -R 1654:1654 /restore'
```

A set without `files.tar` brings back only the database: leave the volume as it is.

A database restored without its files shows the files as lost; files without the database are removed by Nexus
only if the database knows them. Keep the two from the same backup. `cleanup` makes the daily sweep of the files wait:
run `./nexus files sweep` and, if what it counts is right, `./nexus files sweep --yes` (see below).

**On a new server:** copy the folder with its `.env`, start only the database
with `docker compose up -d --wait database`, and begin with step 1. The empty
database `nexus` that is there becomes `nexus_before_restore`.

**What is different afterwards:** everything is as it was at the time of the backup.

| | |
|---|---|
| Devices that signed in since | Are unknown. Their users need a new code |
| Devices and users that were removed since | **Are back. Remove them again** |
| Everybody else | Stays signed in and notices nothing |
| Calls, codes and sessions of that time | `cleanup` removes them |

`cleanup` keeps what somebody has used since the start, so you can run it at
any time.

Was the backup made with an older version? Nexus updates the tables at the start.
A backup of a newer version needs that version.

## Files in messages

The bytes of files are in the volume `files`; the database knows each of them. Nexus keeps the two in step by itself:

| When | What | What it does |
|---|---|---|
| Every minute | Housekeeping | Removes files of deleted messages and conversations, and uploads not sent within a day. Bytes that cannot be deleted are tried again 15 minutes later, with a warning in the log; the others go on |
| Every hour | Verification, a share of the files | A file without its bytes becomes **lost**: the message shows it greyed. Bytes that are back make it ready again. Every file is checked within 7 days |
| Once a day | The sweep | Objects in the store that no file has, older than a day, are **set aside** (quarantine). After 30 days they are deleted |

Objects without a file come from a restore of an older database, or from copying files by hand. They are set aside,
not deleted, because the database may be the wrong one. Two brakes stop the sweep and leave the decision to you:

- **Many at once:** more than 1,000 objects, or more than 5% of the store, are not moved. `./nexus files` says
  `STOPPED: too many`. Check that Nexus uses the right database; then `./nexus files sweep --yes --force`. One
  sweep moves at most 10,000 objects; run it again for the rest.
- **After a restore:** `cleanup` makes the sweep wait (`WAITING`). Look with `./nexus files sweep`, then
  `./nexus files sweep --yes`.

Put back with `./nexus files quarantine restore`; lost files among them are ready again at once. Nexus Admin shows the
same under **Files**. Nothing there shows names or content of files. If the store belongs to another installation
(`nexus-store.json` in the volume has another ID than the database), files are unavailable and nothing is checked or
moved: give Nexus its own volume.

`GraceHours`, `QuarantineDays` and `VerifyDays` under `Nexus:Attachments` change the times
([settings](configuration.md)).

## After an incident

```mermaid
flowchart TD
    Q{What has happened?}
    Q -- "One device was lost<br>or stolen" --> A["Sign out that device:<br>device remove, or Nexus Admin"]
    Q -- "Somebody's account<br>is used by others" --> B["device remove … --all,<br>then a new code in person"]
    Q -- "An administrator's password<br>is known to others" --> C["admin reset …,<br>then read the audit records"]
    Q -- "A backup, .env or the<br>whole server was copied" --> D["All steps below"]
```

If somebody may have had a copy of **the server, the database or `.env`**:

1. **Close the hole** first. Otherwise the new secrets are stolen, too.
2. **Sign out everybody.** A copy of the database does not contain tokens, only
   hashes; a copy of the running server's memory may.

   ```bash
   ./nexus revoke-all --yes
   ./nexus keys renew --yes
   ```

3. **Administrators:** `./nexus admin list`, remove names that you do not know,
   and `./nexus admin reset <name>` for the others.
4. **Change the secrets in `.env`:** [the password of the
   database](#change-the-password-of-the-database), and the key of Meety's
   integration API and the notification secret, in Meety and here. If LiveKit belongs to this
   installation, also `MEETY_LIVEKIT_API_SECRET`. With notifications, also
   `NEXUS_WEB_PUSH_PRIVATE_KEY`: browsers subscribe again when their users open Nexus. Then
   `docker compose up -d --wait` and `./verify.sh`.
5. **Read the audit records** for actions that nobody of you has done. Somebody with access to the
   server could have changed them, too.
6. **Create new codes,** and give them to the users in person or by phone.
7. Think about whom you have to inform: names, and who called whom, are personal data.

## Is it running?

| Address | Meaning |
|---|---|
| `/health/live` | The process answers |
| `/health/ready` | It can work: the database answers, and this server owns it. Checked every 5 seconds. `Degraded` while files are switched on but their store cannot be used; messages still work |
| `/version` | Product, version and commit |

They need no sign-in. Use `https://<your address>/health/ready` for monitoring.
Docker asks it, too, and shows `healthy` in `docker compose ps`.

A sleeping Meety does not make Nexus unready, because people can still sign in. Look
at [Nexus Admin](admin-guide.md#overview) or `./nexus status` for it.

## Logs, traces and metrics

```bash
docker compose logs -f nexus
```

The log has one JSON object in each line. Docker keeps the last 30 MB. Everything that
an administrator does, and every end of a call, has a line, with IDs and without names.

The server can also send logs, traces and metrics with
[OpenTelemetry](https://opentelemetry.io/), for example to Grafana or Aspire:

```bash
NEXUS_OTLP_ENDPOINT=http://collector:4317
```

The receiver must be reachable from the container. If it is away, requests do not become slower.

**What never leaves the server this way:** paths with IDs, search texts, names of
browsers, addresses of callers, names of people, e-mail addresses, codes, tokens and links to meetings. An ID of a
call is in the traces, so that you can find everything that belongs together.

Besides the metrics of ASP.NET Core, .NET and Npgsql there are these:

| Metric | Labels | Meaning |
|---|---|---|
| `nexus.calls.ended` | `type`, `outcome` | Calls that are over |
| `nexus.calls.time_to_ringing` | | From the start of a call until the first device rings |
| `nexus.meetings.request.duration` | `outcome` | How long Meety took |
| `nexus.meetings.admissions` | `outcome` | Requests to Meety to let somebody in: links and [media credentials](client-api.md#with-a-client-of-your-own) |
| `nexus.streams.open` | | Open event streams |
| `nexus.streams.closed` | `reason` | Streams that were closed |
| `nexus.sign_ins` | `who`, `outcome` | Attempts of devices and administrators |
| `nexus.mails` | `outcome` | Attempts to deliver a mail |
| `nexus.admin.actions` | `action` | What administrators do |
| `nexus.client.requests` | `kind`, `contract` | Requests to the Client API by the [kind of client](client-api.md#discovery-document) (`web`, `desktop`, `other`, `none`) and contract (the current one, `older`, `newer`, `unknown`, `none`). Many `older` after an update: clients wait for their update |
| `nexus.database.lock_wait` | | How long changes wait for each other |

Worth a warning: `/health/ready` fails for more than a minute; many
`nexus.calls.ended` with the outcome `failed` or `unavailable`; many refused
`nexus.sign_ins`. With [notifications](deployment.md#notifications): many lines
"has refused a wake" for the same push service (the line names it and its answer), or the error that a provider
"does not work until the server starts again".

## Exit codes

| Code | Meaning | What to do |
|---|---|---|
| 0 | Stopped normally | |
| 1 | Unexpected error | The log has the details. Please report it |
| 2 | A setting is missing or wrong | The log names it |
| 3 | The database could not be reached or used at the start: after a minute of trying, or at once if its certificate is refused | Does it run? Address, password, certificate? See [the connection to the database](#the-connection-to-the-database). Docker starts Nexus again by itself |
| 4 | Another server uses the same database | Stop one. Nexus can have only one server for each database |
| 5 | The tables do not fit this version | They are newer: use the newer version, or the backup. Or they are older, and `NEXUS_MIGRATE_AT_START` is `false` |

## The connection to the database

**When it is encrypted.** With the database of the installation (`compose.database.yaml`), Nexus and
PostgreSQL talk inside the Docker network of the same machine: no TLS and no certificate. With a
[PostgreSQL of your own](deployment.md#a-postgresql-of-your-own) on another machine, the connection
crosses a network and uses TLS with `SSL Mode=VerifyFull`.

**What Nexus checks** when it opens a connection with `VerifyFull`:

- the connection is encrypted, so the password and the data cannot be read on the way;
- the certificate of the database comes from an authority that Nexus trusts: one of the system, or,
  when the connection has `Root Certificate=/etc/nexus/database-ca.crt`, that one;
- it names the host of the connection (`Host=` must be one of the names in the certificate, not
  an IP address or another alias that the certificate does not list);
- it is valid now.

So a server that only pretends to be the database does not get the password. `SSL Mode=Require`
encrypts but checks neither authority nor name; do not use it across a network.

**At the start**, Nexus waits for the database:

| The database | Nexus | Exit code |
|---|---|---|
| answers | becomes ready | |
| does not answer (not started yet, network) | tries for a minute; `/health/live` answers, `/health/ready` does not | 3 after a minute |
| answers, but its certificate is refused | stops at once: waiting cannot help | 3 at once |

Docker (and Kubernetes) start Nexus again after an exit, so a refused certificate shows as a server that
stops again and again. The log says why:

```text
Waiting for the database: …                         (it does not answer yet)
The database cannot be used; stopping               (with the cause below it)
  … Exception while performing SSL handshake
  … The remote certificate was rejected …           (name, authority or date)
```

What to look at when the certificate is refused:

- **The name:** does `Host=` match a name in the certificate? `openssl s_client -starttls postgres
  -connect db.example.com:5432 -servername db.example.com </dev/null | openssl x509 -noout -subject -ext subjectAltName -dates`
  shows the names and the dates.
- **The authority:** is `database-ca.crt` the certificate of the authority that signed the database's
  certificate, and is it mounted at `/etc/nexus/database-ca.crt`?
- **The date:** has the certificate expired?

**A new certificate for the database.** From the same authority: nothing to do. From another
authority: put the new authority's certificate into `database-ca.crt` when the database switches, and
restart Nexus (`docker compose up -d --force-recreate nexus`). Connections that are open stay; new ones
with the old file are refused.

## Change the password of the database

PostgreSQL keeps the password in the database, so changing only `.env` is not
enough:

```bash
new="$(openssl rand -hex 32)"
docker compose exec -T database psql -U nexus -d nexus -c "ALTER ROLE nexus PASSWORD '$new'"
sed -i "s/^NEXUS_DATABASE_PASSWORD=.*/NEXUS_DATABASE_PASSWORD=$new/" .env
docker compose up -d --wait
```

## A newer PostgreSQL

Corrections (18.7 to 18.8) need only a new `NEXUS_POSTGRES_IMAGE`; back up first.

Nexus is made for PostgreSQL 18. Wait with the next main version until the
[changelog](../CHANGELOG.md) names it. It cannot read the files of the old
one: the new server starts empty, and you [restore](#restore) a backup into it.

## Remove Nexus

```bash
docker compose down             # keeps the data
docker compose down -v          # deletes all users, calls and records
```

Delete `.env` and the backups as well. Meety goes on if it is not part of this
installation. Remove the integration of Nexus from it (`MEETY_INTEGRATION_ID` and `MEETY_INTEGRATION_API_KEY`).
