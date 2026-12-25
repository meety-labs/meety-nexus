# Configuration

- [How it works](#how-it-works)
- [Settings in `.env`](#settings-in-env): what you need with Docker Compose
- [Settings of the server](#settings-of-the-server): all of them, for other
  ways to run it

## How it works

```mermaid
flowchart LR
    P["presets/….env.example"] -- "setup.sh" --> E[".env<br>names like NEXUS_URL"]
    E -- "compose.yaml" --> V["Environment of the container<br>names like Nexus__PublicBaseUrl"]
    M["my.yaml<br>your own additions"] --> V
    V --> S["Server<br>checks everything at the start"]
```

- `.env` in `deploy/compose` has the settings of your installation. After a
  change: `docker compose up -d --wait`, then `./verify.sh`.
- Change only `.env`, not the files named `compose….yaml`; then an update is easy.
- The server checks all settings at the start. If one is wrong, it names it in
  the log and stops with exit code 2.
- **Secrets** are marked with 🔑. Nobody else should be able to read `.env`
  (`chmod 600 .env`; `setup.sh` does it).

## Settings in `.env`

### The installation

| Variable | Default | Meaning |
|---|---|---|
| `COMPOSE_PROJECT_NAME` | `meety-nexus` | Name of the containers, volumes and routes. Each installation on a server needs its own. **Changing it later starts with an empty database** |
| `COMPOSE_FILE` | From the preset | The parts of the installation, see the beginning of `compose.yaml` |
| `NEXUS_IMAGE` | `docker.io/russlank/meety-nexus` | Image of Nexus |
| `NEXUS_VERSION` | Required | Its version, for example `0.5.1` |

### Nexus

| Variable | Default | Meaning |
|---|---|---|
| `NEXUS_URL` | Required | Address as people open it, without a path |
| `NEXUS_HOST` | `nexus.localhost` | The name in it, for Traefik |
| `NEXUS_ADMIN_URL` | `http://127.0.0.1:8091` | Address of Nexus Admin as you open it. Empty: there is no Nexus Admin |
| `NEXUS_BIND`, `NEXUS_PORT` | `127.0.0.1`, `8090` | Where this machine listens for Nexus. Only the reverse proxy needs it |
| `NEXUS_ADMIN_BIND`, `NEXUS_ADMIN_PORT` | `127.0.0.1`, `8091` | The same for Nexus Admin. **Leave it at `127.0.0.1`** |
| `NEXUS_REMOVE_DEVICES_AFTER_DAYS` | Empty: never. The presets for servers suggest `180` | Signs out devices that had no contact for so many days. Every contact starts the days again; a device in use stays signed in for ever |
| `NEXUS_HISTORY_DAYS` | `30` | How long calls stay in the history |
| `NEXUS_AUDIT_DAYS` | `365` | How long audit records stay |

### What users can do

| Variable | Default | Meaning |
|---|---|---|
| `NEXUS_PRESENCE` | `true` | People who saved each other see whether the other one is connected. Each user can hide it |
| `NEXUS_MEETINGS` | `true` | Users can create meetings without a call, and plan them if Meety can |
| `NEXUS_MESSAGES` | `true` | Users can write to each other in private conversations. [What is stored](security.md#privacy) |
| `NEXUS_ATTACHMENTS` | `true` | Users can send files in messages. They are kept in the volume `files`. [What is stored](security.md#privacy) |
| `NEXUS_ATTACHMENT_MAX_BYTES` | `25000000` (25 MB) | The largest file. At most 2 GB |
| `NEXUS_ATTACHMENT_QUOTA_BYTES` | `2000000000` (2 GB) | All files of one user together, sent or not |
| `NEXUS_INVITATIONS` | `false` | Users can mail planned meetings to others too. Needs mail. [What that means](security.md#invitations) |
| `NEXUS_INVITATIONS_PER_DAY` | `50` | Mails to others per user in 24 hours. Only mails that were queued count |
| `NEXUS_GRAVATAR` | `false` | Users can take over their picture from gravatar.com. Needs mail. [What Gravatar learns](security.md#privacy) |
| `NEXUS_EMAIL_SIGN_IN` | `false` | Users can sign in with a code sent to their confirmed address. Needs mail. [What that means](security.md#sign-in-by-e-mail) |
| `NEXUS_WEB_PUSH` | `false` | Users can let a closed browser be woken for calls. [How to set it up](deployment.md#notifications), [what that means](security.md#notifications) |
| `NEXUS_WEB_PUSH_PRIVATE_KEY` 🔑 | Required with `NEXUS_WEB_PUSH` | The P-256 key that signs the wakes, as Base64 of PKCS #8 DER. A new key makes every browser subscribe again |
| `NEXUS_WEB_PUSH_SUBJECT` | `NEXUS_URL` | A `mailto:` or `https:` address where the push services can reach you |

### Mail

Without a mail server everything that needs one is hidden. How to set it up: [Mail](deployment.md#mail).

| Variable | Default | Meaning |
|---|---|---|
| `NEXUS_SMTP_HOST` | Empty: no mail | Name of your mail server |
| `NEXUS_SMTP_SECURITY` | `StartTls` | `Tls`: encrypted from the beginning. `None`: not encrypted, only inside your own network |
| `NEXUS_SMTP_PORT` | `587`, with `Tls` `465`, with `None` `25` | Its port |
| `NEXUS_SMTP_USER`, `NEXUS_SMTP_PASSWORD` 🔑 | Empty: without signing in | Account at the mail server |
| `NEXUS_SMTP_FROM` | Required with mail | Sender, like `nexus@example.com` or `Nexus <nexus@example.com>` |

### Database

| Variable | Default | Meaning |
|---|---|---|
| `NEXUS_DATABASE_PASSWORD` 🔑 | Required with `compose.database.yaml` | Used when the database is created. [Changing it later](operations.md#change-the-password-of-the-database) |
| `NEXUS_POSTGRES_IMAGE` | `postgres:18.7` | Stay with 18. A newer main version needs [more than a new number](operations.md#a-newer-postgresql) |
| `NEXUS_DATABASE_CONNECTION` 🔑 | Made from the password | Connection to [a PostgreSQL of your own](deployment.md#a-postgresql-of-your-own) |
| `NEXUS_MIGRATE_AT_START` | `true` | `false`: you update the tables with `migrate` |

### Meety

| Variable | Default | Meaning |
|---|---|---|
| `NEXUS_MEETY_PUBLIC_URL` | Required | Address of Meety as people open it. Links to meetings must begin with it |
| `NEXUS_MEETY_API_KEY` 🔑 | Required | Key of Meety's integration API, at least 32 characters |
| `NEXUS_MEETY_API_URL` | The public address | Address of Meety for Nexus itself. With `compose.meety.yaml` it is set already |
| `NEXUS_MEETY_NOTIFICATION_SECRET` 🔑, `NEXUS_MEETY_NOTIFICATION_KEY_ID` | Empty: no notifications | Secret and key id of Meety's notifications for Nexus, as the integration has them there. With `compose.meety.yaml` the secret is required and the key id is `1` |

### Reverse proxy

| Variable | Default | Meaning |
|---|---|---|
| `NEXUS_TRUSTED_PROXY_NETWORK` | Empty: nobody | Network of the proxy. Only from there Nexus believes `X-Forwarded-For`. `verify.sh` names the right one |
| `NEXUS_EDGE_NETWORK` | `meety-nexus-edge` | Docker network that Nexus shares with the proxy |
| `NEXUS_EDGE_NETWORK_EXTERNAL` | `false` | `true`: the network exists already |
| `NEXUS_TRAEFIK_ENABLE` | `false` | `true`: Traefik finds Nexus by its labels |
| `NEXUS_TRAEFIK_ENTRYPOINT` | `websecure` | Name of the entry point with HTTPS |
| `NEXUS_TRAEFIK_CERTRESOLVER` | `letsencrypt` | Name of the certificate resolver |
| `NEXUS_ADMIN_HOST` | Required with `compose.admin-proxy.yaml` | Name of Nexus Admin in Traefik |
| `NEXUS_ADMIN_ALLOWED_NETWORKS` | Required with `compose.admin-proxy.yaml` | Networks that may open it, separated by commas. `0.0.0.0/0,::/0`: everybody, [a risk](security.md#nexus-admin-on-the-internet) |

Only for the Traefik that comes with `compose.traefik.yaml`:

| Variable | Default | Meaning |
|---|---|---|
| `NEXUS_TRAEFIK_IMAGE` | `traefik:v3.7.20` | Image |
| `NEXUS_TRAEFIK_BIND` | `0.0.0.0` | Address on which it listens |
| `NEXUS_TRAEFIK_HTTP_PORT`, `NEXUS_TRAEFIK_HTTPS_PORT` | `80`, `443` | Ports. Certificates need 443 to be reachable from the internet |
| `NEXUS_ACME_EMAIL` | Empty | Let's Encrypt writes to it if something is wrong |
| `NEXUS_ACME_SERVER` | Let's Encrypt | For trying: `https://acme-staging-v02.api.letsencrypt.org/directory` |

### Meety and LiveKit beside Nexus

Only with `compose.meety.yaml`. Meety has more settings; they are in
[its documentation](https://github.com/russlank/meety/blob/main/doc/configuration.md)
and can be added in a file of your own.

| Variable | Default | Meaning |
|---|---|---|
| `MEETY_IMAGE` | `docker.io/russlank/meety:0.5.1` | Image of Meety |
| `MEETY_MEET_HOST` | `meet.localhost` | Name of Meety, for Traefik |
| `MEETY_CREATION_CODE` 🔑 | Empty: everybody may | Code for starting a meeting on Meety's own page |
| `MEETY_SCHEDULING_SIGNING_SECRET` 🔑 | Empty: no planning | Signs the links of planned meetings (`openssl rand -base64 32`). A new one ends all planned links |
| `MEETY_APP_BIND`, `MEETY_APP_PORT` | `127.0.0.1`, `8080` | Where this machine listens for Meety |
| `MEETY_LIVEKIT_IMAGE` | `livekit/livekit-server:v1.13.11` | Image of LiveKit. Take the one that belongs to the version of Meety |
| `MEETY_LIVEKIT_PUBLIC_URL` | Required | Address for signalling, `wss://…` |
| `MEETY_RTC_HOST` | `rtc.localhost` | The name in it, for Traefik |
| `MEETY_LIVEKIT_API_KEY`, `MEETY_LIVEKIT_API_SECRET` 🔑 | Required | With them Meety signs in at LiveKit. The secret has at least 32 characters |
| `MEETY_LIVEKIT_HTTP_BIND`, `MEETY_LIVEKIT_HTTP_PORT` | `127.0.0.1`, `7880` | Where this machine listens for signalling |
| `MEETY_RTC_BIND` | `0.0.0.0` | Address for sound and picture |
| `MEETY_RTC_UDP_PORT`, `MEETY_RTC_TCP_PORT` | `7882`, `7881` | Ports for sound and picture. Open them |
| `MEETY_RTC_USE_EXTERNAL_IP` | `false` | `true`: LiveKit finds out its public address |
| `MEETY_RTC_NODE_IP` | Empty | Its address, if it cannot be found out |
| `MEETY_TURN_ENABLED` | `false` | Help for networks with strict firewalls |
| `MEETY_TURN_HOST` | `turn.localhost` | Its name |
| `MEETY_TURN_UDP_PORT` | `3478` | Its port. Open it |

### Logs, traces and metrics

Nothing leaves the server unless you name a receiver. What is sent:
[Operations](operations.md#logs-traces-and-metrics).

| Variable | Default | Meaning |
|---|---|---|
| `NEXUS_OTLP_ENDPOINT` | Empty: nothing is sent | Address of an OpenTelemetry receiver |
| `NEXUS_OTLP_PROTOCOL` | `grpc` | Or `http/protobuf` |
| `NEXUS_OTLP_HEADERS` 🔑 | Empty | For example a key for the receiver |
| `NEXUS_OTLP_SERVICE_NAME` | `meety-nexus` | Name of this server there |

## Settings of the server

The server reads these from its environment, with two underscores instead of the
colon: `Nexus__PublicBaseUrl`. With Docker Compose, write those that have no variable
above into a file of your own and add it to `COMPOSE_FILE`:

```yaml
# my.yaml
services:
  nexus:
    environment:
      Nexus__Calls__RingingSeconds: "60"
```

| Setting | Default | Meaning |
|---|---|---|
| `Nexus:PublicBaseUrl` | Required | Address of the web client as browsers use it, without a path. HTTPS, except on this machine |
| `Nexus:Database:ConnectionString` 🔑 | Required | PostgreSQL |
| `Nexus:Database:MigrateAtStart` | `true` | Update the tables at the start |
| `Nexus:Meety:PublicUrl` | Required | Address of Meety as people open it, without a path. Links to meetings must have it. HTTPS, except on this machine |
| `Nexus:Meety:ApiUrl` | The public one | Address for requests of the server, for example in a container network |
| `Nexus:Meety:ApiKey` 🔑 | Required | Key of Meety's integration API |
| `Nexus:Meety:NotificationSecret` 🔑, `NotificationKeyId` | Empty: Nexus takes no notifications | Meety's [notifications](architecture.md#meetings) end calls sooner. The integration's `NotificationSecret` (at least 32 characters) and `NotificationKeyId` (1 to 32 letters or digits) in Meety, set together. Its `NotificationUrl` there is `<Nexus:PublicBaseUrl>/integration/meety/v1/notifications` |
| `Nexus:Proxy:TrustedNetworks:0`, `:1`, … | None | Networks of the reverse proxies, like `172.19.0.0/16`. Only they may say where a request comes from |
| `Nexus:Admin:PublicBaseUrl` | Empty: no Nexus Admin, and its port is closed | Address of Nexus Admin as browsers use it, without a path. Not the one of the web client. HTTPS, except on this machine |
| `Nexus:Admin:ListenUrl` | `http://127.0.0.1:8091` | Where the server listens for Nexus Admin. In the image: `http://*:8091` |
| `Nexus:Admin:SocketPath` | `meety-nexus/admin.sock` in the user's folder for application data | Socket for the [commands](operations.md#commands). Its folder must be open to the server's user only. In the image: `/run/nexus/admin.sock` |
| `Nexus:Accounts:CodeHours` | `24` | How long a code from an administrator is valid |
| `Nexus:Accounts:InvitationHours` | `72` | How long an invitation is valid unless the administrator chooses otherwise. 1 to 720 |
| `Nexus:Accounts:OwnCodeMinutes` | `10` | How long a code from an own device is valid |
| `Nexus:Accounts:CodesPerMinute` | `10` | Codes that a user can create |
| `Nexus:Accounts:EnrolmentsPerMinute` | `10` | Attempts to sign in a device, per address |
| `Nexus:Accounts:SearchesPerMinute` | `60` | Searches per user |
| `Nexus:Accounts:Presence` | `true` | People who saved each other see whether the other one is connected |
| `Nexus:Mail:Host` | Empty: no mail | Name of the mail server |
| `Nexus:Mail:Security` | `StartTls` | `StartTls`, `Tls` or `None` |
| `Nexus:Mail:Port` | `587`, `465` or `25` | Port of the mail server; the default depends on `Security` |
| `Nexus:Mail:UserName`, `Nexus:Mail:Password` 🔑 | Empty | Account at the mail server |
| `Nexus:Mail:From` | Required with mail | Sender |
| `Nexus:Email:SignIn` | `false` | Users can sign in with a code sent to their confirmed address |
| `Nexus:Email:CodeMinutes` | `10` | How long a code from a mail is valid |
| `Nexus:Email:MailsPerHour` | `6` | Mails with codes to one address, whoever asks for them |
| `Nexus:Pictures:Gravatar` | `false` | Users can take over their picture from gravatar.com |
| `Nexus:Notifications:WebPush:Enabled` | `false` | Closed browsers can be woken for calls (`NEXUS_WEB_PUSH`) |
| `Nexus:Notifications:WebPush:PrivateKey` 🔑 | Required when enabled | The P-256 key that signs the wakes (`NEXUS_WEB_PUSH_PRIVATE_KEY`) |
| `Nexus:Notifications:WebPush:Subject` | `Nexus:PublicBaseUrl` | Where the push services can reach you (`NEXUS_WEB_PUSH_SUBJECT`) |
| `Nexus:Notifications:WebPush:Hosts:0`, `:1`, … | The services of Chrome, Edge, Firefox and Safari | The only push services that Nexus sends to; `*.` stands for any subdomain |
| `Nexus:Meetings:OnRequest` | `true` | Users can create meetings without a call |
| `Nexus:Meetings:PerHour` | `20` | Meetings that a user can create |
| `Nexus:Meetings:InviteOthers` | `false` | Users can mail a meeting's link to addresses other than their own (`NEXUS_INVITATIONS`) |
| `Nexus:Meetings:InvitationsPerDay` | `50` | Such mails per user in 24 hours (`NEXUS_INVITATIONS_PER_DAY`) |
| `Nexus:Messages:Enabled` | `true` | Users can write to each other in private conversations |
| `Nexus:Messages:MaxMembers` | `100` | Members of a group, the creator included. 2 to 1000 |
| `Nexus:Messages:MessagesPerMinute` | `60` | Messages that a user can send |
| `Nexus:Messages:ConversationsPerHour` | `30` | Conversations that a user can start |
| `Nexus:Attachments:Enabled` | `true` | Users can send files in messages. Off, nothing is deleted |
| `Nexus:Attachments:MaxFileBytes` | `25000000` | The largest file, up to 2 GB |
| `Nexus:Attachments:MaxPerMessage` | `10` | Files in one message. 1 to 50 |
| `Nexus:Attachments:QuotaPerUserBytes` | `2000000000` | All files of one user together, sent or not |
| `Nexus:Attachments:UnsentHours` | `24` | Files not sent with a message within this time are removed |
| `Nexus:Attachments:GraceHours` | `24` | An object in the store that no file has is set aside only when it is older |
| `Nexus:Attachments:QuarantineDays` | `30` | What is set aside is deleted after so many days |
| `Nexus:Attachments:VerifyDays` | `7` | Every file is checked in the store within so many days |
| `Nexus:Attachments:UploadsPerMinute` | `30` | Uploads that a user can begin |
| `Nexus:Files:Store` | `Folder` | Where the bytes of files are kept; `Folder` is the only kind so far |
| `Nexus:Files:Folder` | `/var/lib/nexus/files` | Where the bytes of files are kept. An absolute path, on a volume of its own |
| `Nexus:Files:MinFreeBytes` | `2000000000` | Uploads stop when less than this would stay free on the volume |
| `Nexus:Files:MinFreePercent` | `5` | The same, as a share of the volume; the larger of the two counts |
| `Nexus:Devices:RemoveAfterUnusedDays` | Empty: never | Signs out devices that had no contact for so many days |
| `Nexus:Audit:KeepDays` | `365` | How long audit records stay |
| `Nexus:Calls:ConnectingSeconds` | `20` | Time for a device to report that it rings |
| `Nexus:Calls:RingingSeconds` | `45` | Time to answer |
| `Nexus:Calls:ProvisioningSeconds` | `30` | Time to create the meeting |
| `Nexus:Calls:ReadyMinutes` | `240` | The time limit: then the call and its meeting end. `0` switches it off; Meety's own maximum still applies |
| `Nexus:Calls:JoinAllowanceSeconds` | `120` | From `ready`, for the second of the two to come into the meeting while the first is there |
| `Nexus:Calls:AbsenceSeconds` | `60` | For one of the two who has left the meeting to come back while the other is there |
| `Nexus:Calls:HistoryDays` | `30` | How long calls stay in the history |
| `Nexus:Calls:StartsPerMinute` | `10` | Calls that a user may start |
| `Nexus:Discovery:InstallationName` | Empty | What clients show for this server when it is added; up to 80 characters |
| `Nexus:Discovery:Desktop:Minimum` | What the release needs | Older versions of Desktop are told to update. Never below what the release needs |
| `Nexus:Discovery:Desktop:Recommended` | What the release was tested with | Older versions of Desktop get a quiet notice; not below `Minimum` |
| `Nexus:Discovery:Desktop:Official` | `true` | Name the official public release page and its files too |
| `Nexus:Discovery:Desktop:Releases` | The official page | A page of your own with the releases |
| `Nexus:Discovery:Desktop:Downloads:0:Platform`, `:Kind`, `:Url`, `:Sha256`; `:1:…`, … | None | Files of your own, named before the official ones: a mirror, or for installations without internet. `Platform` like `windows-x64`, `Kind` like `installer`; `Url` HTTPS or a path below the address of Nexus; up to 12 files |
| `ASPNETCORE_URLS` | `http://*:8090` in the image | Where the server listens for clients |
| `OTEL_…` | Empty | The [standard variables](https://opentelemetry.io/docs/specs/otel/configuration/sdk-environment-variables/) for sending logs, traces and metrics |
