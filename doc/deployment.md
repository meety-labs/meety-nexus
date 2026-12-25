# Deployment

How to install Meety Nexus with Docker Compose, on your own computer or on a
server. For Kubernetes there is [an example](../deploy/kubernetes/README.md).

- [What you get](#what-you-get)
- [Choose a way](#choose-a-way)
- [On this computer](#on-this-computer)
- [A server that has nothing yet](#a-server-that-has-nothing-yet)
- [A server with Meety](#a-server-with-meety)
- [Check the installation](#check-the-installation)
- [The first users](#the-first-users)
- [Mail](#mail)
- [Another reverse proxy](#another-reverse-proxy)
- [Nexus Admin at its own address](#nexus-admin-at-its-own-address)
- [A PostgreSQL of your own](#a-postgresql-of-your-own)
- [Update](#update)
- [Problems](#problems)

Every setting: [Configuration](configuration.md). Backups and everything after
the installation: [Operations](operations.md).

## What you get

```mermaid
flowchart LR
    B[Browsers] -- "HTTPS 443" --> T[Reverse proxy]
    subgraph Server
        T --> N["Nexus<br>accounts, ringing, messages"]
        T --> M["Meety<br>meetings"]
        T -- signalling --> L["LiveKit<br>sound and picture"]
        N --> D[(PostgreSQL)]
        N --> F[(Files)]
        N -- "asks for a meeting" --> M
        M --> L
    end
    B -- "TCP 7881, UDP 7882, 3478<br>sound and picture" --> L
    A[Your computer] -- "SSH tunnel" --> N
```

| Part | Task | Keeps |
|---|---|---|
| Nexus | Accounts, devices, calls, messages, and the two web applications | Nothing itself |
| PostgreSQL | The database of Nexus | **Everything** that Nexus knows, except files |
| Volume `files` | Files sent in messages | Their bytes; the database knows their names |
| Meety | Meetings | One key for names in cookies |
| LiveKit | Passes on sound and picture | Nothing |
| Reverse proxy | HTTPS | Certificates |

Meety does not need Nexus. Installing, stopping or removing Nexus does not
change a Meety that runs already.

## Choose a way

| | Preset | You need |
|---|---|---|
| Try it, or write a client | [`local`](#on-this-computer) | Docker |
| A server that has nothing yet | [`complete`](#a-server-that-has-nothing-yet) | A server with a public address, four names in the DNS |
| A server with Meety and a reverse proxy | [`existing-meety`](#a-server-with-meety) | Meety 0.5 ([which one](#which-meety)), one name in the DNS |

For all of them: Docker Engine 25 or newer with Compose v2, and for the check
`curl` and `python3`. One processor core and 1 GB of memory are enough for
Nexus and PostgreSQL in a small group. For meetings, see the
[requirements of Meety](https://github.com/russlank/meety/blob/main/doc/deployment.md#requirements).
The image is made for `amd64` and `arm64`; the one for `arm64` has not been tried on
such a machine yet.

Get the folder of the installation. You need nothing else from this repository:

```bash
git clone https://github.com/russlank/meety-nexus.git
cd meety-nexus/deploy/compose
```

`setup.sh` then writes the file `.env` with all settings and new passwords. It
never replaces an existing one. **`.env` contains secrets:** keep a copy in a
safe place, and never commit it.

## On this computer

Everything runs on your computer, without HTTPS. Other devices cannot use it,
because browsers allow a microphone only with HTTPS or on the computer itself.

```bash
./setup.sh local
docker compose up -d --wait
./verify.sh
```

| Address | |
|---|---|
| `http://127.0.0.1:8090` | Nexus |
| `http://127.0.0.1:8091` | Nexus Admin |
| `http://127.0.0.1:8080` | Meety |

Create [two users](#the-first-users) and sign in as the second one in a
private window or another browser. Use Chrome, Edge or Firefox: Safari keeps
the sign-in only with HTTPS.

If a meeting opens but there is no sound, look at `MEETY_RTC_NODE_IP` in
`.env`: it must be the address of this computer in its network, not
`127.0.0.1`. It changes when you join another network.

To remove everything, with all data: `docker compose down -v`.

## A server that has nothing yet

### 1. Names and ports

Four names must lead to the server, for example:

| Name | For |
|---|---|
| `nexus.your-domain.org` | Nexus |
| `meet.your-domain.org` | Meety |
| `rtc.your-domain.org` | Signalling of LiveKit |
| `turn.your-domain.org` | Sound and picture through strict firewalls |

Open these ports in the firewall of the server, and forward them if it is
behind a router:

| Port | For |
|---|---|
| TCP 80, 443 | Web pages. Port 80 only leads to HTTPS |
| UDP 7882 | Sound and picture |
| TCP 7881 | The same where UDP is blocked |
| UDP 3478 | TURN, for difficult networks |

The other ports stay closed: Nexus, its administration and Meety listen only to the
server itself.

### 2. Install

```bash
./setup.sh complete your-domain.org
nano .env                # NEXUS_ACME_EMAIL, and other names if you like
docker compose up -d --wait
./verify.sh
```

Traefik gets the certificates from Let's Encrypt during the first minute. If
you are not sure about names and ports, set `NEXUS_ACME_SERVER` to the test server
first (it is in `.env`): browsers do not trust its certificates, but mistakes do not
count against the limits of Let's Encrypt.

### 3. Meety's own page

`https://meet.your-domain.org` can start meetings, too. `setup.sh` has set a
code for that (`MEETY_CREATION_CODE`), so that strangers cannot. Calls from
Nexus do not need it.

## A server with Meety

Nexus and PostgreSQL are added. Meety stays as it is, with one change: its
integration API must be on.

### 1. A key from Meety

Nexus needs a key with at least 32 characters, made for it alone. In the
installation of **Meety**, see
[its guide](https://github.com/russlank/meety/blob/main/doc/integration-api.md):

```bash
openssl rand -base64 32                 # put it into Meety's .env, Nexus as one integration:
# MEETY_INTEGRATION_ID=nexus
# MEETY_INTEGRATION_API_KEY=<the key>
docker compose up -d --wait             # in the folder of Meety
```

Users can plan meetings for later only if Meety has a signing secret
(`MEETY_SCHEDULING_SIGNING_SECRET` there). Without it, they get meetings for now.

### 2. Install

Let `nexus.your-domain.org` lead to the reverse proxy. Then, in
`deploy/compose` of **Nexus**:

```bash
./setup.sh existing-meety your-domain.org
nano .env
docker compose up -d --wait
./verify.sh
```

Look at these lines in `.env`:

| Line | Value |
|---|---|
| `NEXUS_MEETY_PUBLIC_URL` | The address of Meety as people open it |
| `NEXUS_MEETY_API_KEY` | The key from step 1 |
| `NEXUS_EDGE_NETWORK` | The Docker network of your Traefik |
| `NEXUS_TRAEFIK_ENTRYPOINT`, `NEXUS_TRAEFIK_CERTRESOLVER` | Their names in your Traefik |

You have no Traefik? See [Another reverse proxy](#another-reverse-proxy).

**Calls end sooner** when Meety tells Nexus about its meetings. Optional; otherwise Nexus notices within 2 minutes.
In Meety's `.env`, with LiveKit's webhooks on there:

```bash
MEETY_INTEGRATION_NOTIFICATION_URL=https://nexus.your-domain.org/integration/meety/v1/notifications
MEETY_INTEGRATION_NOTIFICATION_SECRET=<openssl rand -hex 32>
MEETY_INTEGRATION_NOTIFICATION_KEY_ID=1
```

and the same secret and key id in `NEXUS_MEETY_NOTIFICATION_SECRET` and `NEXUS_MEETY_NOTIFICATION_KEY_ID` here.

**Back to Nexus after a meeting:** `MEETY_INTEGRATION_RETURN_ORIGIN=https://nexus.your-domain.org` in Meety's `.env`.
Without it, Meety's page closes instead, and Nexus writes a warning.

**Can Nexus reach Meety?** It uses the public address. Some routers do not let a
server use its own public address. Then name an address inside:

- Meety on the same Docker host: `NEXUS_MEETY_API_URL=http://<name of its container>:8080`.
  Both must be in the same network, for example the one of Traefik.
- Meety elsewhere in your network: its address there, if possible with HTTPS,
  because the key is sent with every request.

### Two installations on one server

Copy the folder and give the second one its own `COMPOSE_PROJECT_NAME`, names,
`NEXUS_PORT` and `NEXUS_ADMIN_PORT` (also in `NEXUS_ADMIN_URL`). Two with the
same project name disturb each other.

## Check the installation

```bash
./verify.sh
```

It goes the same way as your users: certificate, headers, proxy, and a whole
call between two users that it creates and deletes again. It shows no
secrets. At the end there must be `0 failed`. A warning says what could be better.

```console
== https://nexus.your-domain.org
PASS  answers, and the database is ready
PASS  hands out the web client
…
== A call between two users
PASS  two users sign in with a code
PASS  news arrive at once
PASS  a call starts, and the other side is told
PASS  Meety creates a meeting for the call
PASS  the link opens at https://meet.your-domain.org

0 failed, 0 warnings
```

It cannot hear. So make one real call **between two networks**, for example a
computer at home and a phone on mobile data.

Then schedule the [nightly backup](operations.md#back-up): it is part of the installation.

## The first users

```bash
./nexus user create alice --name "Alice Berg"
./nexus code create alice
```

Alice opens the link, or the address of Nexus, and signs in with the code.
Create a second user and [call](user-guide.md).

For [Nexus Admin](admin-guide.md), create an administrator and open the link
that it shows, through a tunnel:

```bash
./nexus admin create root
```

## Mail

Nexus works without mail. With a mail server, users can give an e-mail address, and, if you want that, get their codes to sign in
by e-mail, so you do not have to hand them over. In `.env`:

```bash
NEXUS_SMTP_HOST=smtp.example.com
NEXUS_SMTP_USER=nexus@example.com
NEXUS_SMTP_PASSWORD=…
NEXUS_SMTP_FROM=nexus@example.com
NEXUS_EMAIL_SIGN_IN=true   # read "Sign-in by e-mail" in the security guide first
```

```bash
docker compose up -d --wait
./nexus mail test you@example.com
```

- Use an account that may send only as this address. Let the domain allow your mail server to send for it
  (SPF, DKIM), or the mails end up as spam.
- `./nexus user edit alice --email alice@example.com` sets the address of a user. Users can also enter it in their
  settings and confirm it with a code.
- Nexus tries for some minutes to deliver a mail. If the mail server is away for longer, the user asks for another code. Codes from
  you and from an own device work without mail.
- With mail, users can get the link of a planned meeting by mail, with a calendar file. `NEXUS_INVITATIONS=true`
  lets them mail it to others too: read [Invitations](security.md#invitations) first.
- What an open sign-in by e-mail means: [Security](security.md#sign-in-by-e-mail). All settings:
  [Configuration](configuration.md#mail).

## Notifications

Nexus rings while its page is open. With notifications on, it can also wake a closed browser, and Chrome on
Android or Nexus on the Home Screen of an iPhone, through the push service of the browser's maker. Each user
turns it on per device under **Settings**. In `.env`:

```bash
NEXUS_WEB_PUSH=true
NEXUS_WEB_PUSH_PRIVATE_KEY=…   # see below
NEXUS_WEB_PUSH_SUBJECT=mailto:you@example.com
```

Make the key once and keep it with your other secrets:

```bash
openssl ecparam -name prime256v1 -genkey -noout | openssl pkcs8 -topk8 -nocrypt -outform DER | base64 | tr -d '\n'
```

- It needs HTTPS, and Nexus must reach the internet on port 443: `fcm.googleapis.com` (Chrome, Edge on Android),
  `*.push.services.mozilla.com` (Firefox), `web.push.apple.com` (Safari), `*.notify.windows.com` (Edge on Windows).
  Nexus uses no proxy for it.
- `NEXUS_WEB_PUSH=false` stops it at once. The subscriptions stay until you switch it on again.
- A new key works only after each browser has subscribed again: users open Nexus once.
- The Desktop program needs none of this: it keeps its own connection. But a call to a phone that only shows the
  notification is in the state `notified`, which Desktop 0.1.6 and earlier do not know: they lose track of such a
  call. **Update the Desktop program first**, to a version built with the client 0.4.6 or later, and let users
  reload open pages of Nexus.
- What the push services learn: [Security](security.md#notifications).

## Another reverse proxy

Any proxy works if it does three things:

1. It ends HTTPS and passes `https://nexus.your-domain.org` on to
   `127.0.0.1:8090`.
2. It passes on answers **at once**. Otherwise no call rings.
3. It sends the address of the caller as `X-Forwarded-For`, and removes what the caller
   claimed there. Without it, all people share one limit for signing in.

In `.env`:

```bash
NEXUS_TRAEFIK_ENABLE=false
NEXUS_EDGE_NETWORK=meety-nexus-edge
NEXUS_EDGE_NETWORK_EXTERNAL=false
NEXUS_TRUSTED_PROXY_NETWORK=172.16.0.0/12     # verify.sh says how to make it narrower
```

A proxy that runs on the server itself, and not in a container, reaches Nexus
through the address of this Docker network. That is why the network is the
right value there, too.

**Caddy:**

```caddyfile
nexus.your-domain.org {
    reverse_proxy 127.0.0.1:8090
}
```

**nginx:**

```nginx
server {
    listen 443 ssl;
    http2 on;                       # browsers allow only six connections without it
    server_name nexus.your-domain.org;
    ssl_certificate     /etc/letsencrypt/live/nexus.your-domain.org/fullchain.pem;
    ssl_certificate_key /etc/letsencrypt/live/nexus.your-domain.org/privkey.pem;

    location / {
        proxy_pass http://127.0.0.1:8090;
        proxy_http_version 1.1;
        proxy_set_header Connection "";
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-For $remote_addr;
    }
}
```

nginx and Caddy pass the event stream on at once, because Nexus asks them to. With another
proxy, switch buffering off for `/api/v1/events`.
**Do not pass on port 8091:** it belongs to [Nexus Admin](#nexus-admin-at-its-own-address).

## Nexus Admin at its own address

Normally Nexus Admin can be reached only [through a tunnel](admin-guide.md#open-nexus-admin).
That is the safest way, and it needs no further setting.

With Traefik it can get an address of its own, with HTTPS. Let the name lead to the server like the one of
Nexus. In `.env`:

```bash
COMPOSE_FILE=compose.yaml:compose.database.yaml:compose.admin-proxy.yaml   # added at the end of your line
NEXUS_ADMIN_HOST=nexus-admin.your-domain.org
NEXUS_ADMIN_URL=https://nexus-admin.your-domain.org
NEXUS_ADMIN_ALLOWED_NETWORKS=0.0.0.0/0,::/0
```

Then `docker compose up -d --wait` and `./verify.sh`.

> **This opens Nexus Admin to the whole internet, and only passwords protect it.** There is no second factor.
> Whoever gets in can sign in as any user, see who calls whom, and delete everybody. Read
> [Nexus Admin on the internet](security.md#nexus-admin-on-the-internet) before you do it.

**Safer: only for your networks.** Name the addresses from which you work, for example the fixed one of your home
and your VPN. Everybody else gets `403`:

```bash
NEXUS_ADMIN_ALLOWED_NETWORKS=203.0.113.7/32,10.8.0.0/24
```

- Try it from elsewhere, for example with a phone without Wi-Fi.
- Traefik must see the real addresses of the callers. If it refuses everybody, look at what is in front of it.
  Do not add the network of Docker to the list: that can let everybody in.
- If your address changes and you are locked out, change the line on the server. [The commands](operations.md#commands)
  always work there.

**The tunnel does not work any more,** because Nexus Admin accepts changes only from its address. To go back,
remove the file from `COMPOSE_FILE` and set `NEXUS_ADMIN_URL=http://127.0.0.1:8091`.

**With another proxy,** lead the name to `127.0.0.1:8091` and set only `NEXUS_ADMIN_URL`. Limit the addresses there.

## A PostgreSQL of your own

Version 18. In `.env`, remove `compose.database.yaml` from `COMPOSE_FILE` and
the line `NEXUS_DATABASE_PASSWORD`, and add:

```bash
NEXUS_DATABASE_CONNECTION=Host=db.example.com;Database=nexus;Username=nexus;Password=…;SSL Mode=VerifyFull
```

- **Use `SSL Mode=VerifyFull`** when the database is on another machine. Then
  Nexus refuses a server with a wrong certificate, and stops at once with exit code 3
  ([what it checks, and what to look at](operations.md#the-connection-to-the-database)).
- For a certificate of your own authority, hand its certificate into the container. Write a file
  `my.yaml`, add it to `COMPOSE_FILE`, and add
  `Root Certificate=/etc/nexus/database-ca.crt` to the connection:

  ```yaml
  services:
    nexus:
      volumes: ["./database-ca.crt:/etc/nexus/database-ca.crt:ro"]
  ```

- Without `compose.database.yaml` the container has only the network of the proxy. The
  database must be reachable from there.
- **Connect directly,** not through PgBouncer in transaction mode: Nexus holds a lock on one connection
  for as long as it runs.
- Nexus opens at most about 25 connections.

### An account that cannot change tables

If your rules want it, one account owns the tables and Nexus uses another one:

```bash
# For every new version, with the owner, while Nexus is stopped:
docker compose run --rm --no-deps \
  -e "Nexus__Database__ConnectionString=Host=…;Username=nexus_owner;…" nexus migrate
```

```sql
-- As the owner, after the first time and after versions with new tables:
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO nexus_server;
GRANT USAGE ON ALL SEQUENCES IN SCHEMA public TO nexus_server;
```

Set `NEXUS_MIGRATE_AT_START=false`. If the tables are too old, the server says so
and stops with code 5.

## Update

```mermaid
flowchart LR
    R[Read the changelog] --> B[Back up] --> V["New NEXUS_VERSION in .env"] --> P["docker compose pull<br>docker compose up -d --wait"] --> C["./verify.sh"]
    C -- "something is wrong" --> Z["Restore the backup<br>with the old version"]
```

```bash
./backup.sh                           # database, files and .env, in backups/
git pull                              # newer files of the installation
nano .env                             # NEXUS_VERSION
docker compose pull
docker compose up -d --wait
./verify.sh
```

- Nexus is away for some seconds. Open pages connect again by themselves, and
  meetings go on.
- Nexus updates its tables at the start. **There is no way back without the
  backup:** an older version refuses newer tables (exit code 5). See
  [Restore](operations.md#restore).
- Compare your `.env` with the preset after an update; the changelog names new
  settings.

| `NEXUS_VERSION` | Follows |
|---|---|
| `0.5.1` | Nothing. Recommended |
| `0.5` | Every release of 0.5. They can change the tables. Only with backups that you have tried |
| `latest` | Every release. Only with backups that you have tried |

### Which Meety

**Take the same first two numbers:** every Nexus 0.5.x works with every Meety 0.5.x.
The last number may differ. Nexus 0.5 needs Meety 0.5: calls use its meetings by reference and admissions, which
Meety 0.4 does not have. Nexus reports an older Meety on the dashboard.

- **Updating: Meety first, then Nexus.** With `compose.meety.yaml` both come
  together, unless `MEETY_IMAGE` is set.
- **Going back: Nexus first,** with its backup, then Meety.

Other pairs that were tried:

| Nexus | Meety | Result |
|---|---|---|
| 0.5.1 | 0.5.0 | Works (the tests against Meety) |
| 0.1.0 | 0.4.0 | Works |
| 0.4.2 | 0.4.1 | Works; meeting tabs stay open after leaving |
| 0.4.0 | 0.3.2 | Calls work. [Clients that show the conversation themselves](client-api.md#with-a-client-of-your-own) do not |

Before its version 1.0.0, Meety may change the API that Nexus uses. So give Meety
a fixed version too, not `latest`. Before you take one with other first numbers, read its
[changelog](https://github.com/russlank/meety/blob/main/CHANGELOG.md): a change of the integration API is at the top of the
release. After every update run `./verify.sh`, which makes a whole call.

## Problems

First: `./verify.sh`, then `docker compose ps` and `docker compose logs nexus`.

| What you see | Why, and what to do |
|---|---|
| `nexus` starts again and again | The log has the reason, the [exit code](operations.md#exit-codes) the kind: 2 a setting, 3 the database, 4 a second server on the same database, 5 the tables are newer |
| "password authentication failed" | `NEXUS_DATABASE_PASSWORD` was changed after the first start. PostgreSQL keeps the first one: [change it there](operations.md#change-the-password-of-the-database) |
| No certificate | Do the names lead to this server? Is port 443 open? See `docker compose logs traefik` |
| `404` from the proxy | Traefik does not know the container: is `NEXUS_EDGE_NETWORK` its network, and `NEXUS_TRAEFIK_ENABLE=true`? |
| "Not connected" in the page, or calls do not ring | The proxy holds back the events. See [Another reverse proxy](#another-reverse-proxy) |
| "Too many attempts" for everybody | `NEXUS_TRUSTED_PROXY_NETWORK` does not contain the proxy, so all people look like one |
| "The meeting could not be created" | Nexus cannot use Meety. The log says why: wrong key, integration API off, or an address that does not answer |
| "Check `Nexus:Meety:PublicUrl`" in the log | Meety's links lead to another address than `NEXUS_MEETY_PUBLIC_URL` |
| A meeting opens, without sound or picture | The ports of LiveKit are closed, or it names the wrong address. See [Meety's guide](https://github.com/russlank/meety/blob/main/doc/deployment.md#troubleshooting) |
| Nexus Admin: the sign-in does not stay | Open exactly the address in `NEXUS_ADMIN_URL`: `127.0.0.1`, not `localhost`, with the same port. Not Safari without HTTPS |
| "No answer from a running server" from `./nexus` | The server does not run. Look at its log |
