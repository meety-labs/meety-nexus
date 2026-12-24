# Client API

For people who write a program that makes or receives calls: an app for a
phone, a doorbell, a bot, a command line tool. The web client uses the same
API and nothing else.

- [Overview](#overview)
- [Try it in five minutes](#try-it-in-five-minutes)
- [Basics](#basics): address, signing in, repeating requests
- [The life of a client](#the-life-of-a-client): first contact, connection, conversations, sending, coming back, what to keep, updates
- [A call from beginning to end](#a-call-from-beginning-to-end)
- [States of a call](#states-of-a-call)
- [Events](#events): how a client learns that something has changed
- [The meeting](#the-meeting)
- [All requests](#all-requests)
- [Settings of a user](#settings-of-a-user)
- [Problems](#problems)
- [Apps for phones](#apps-for-phones)
- [What may change](#what-may-change)
- [Checklist for a client](#checklist-for-a-client)

The exact description for tools and generated code is
[client-openapi-v1.json](api/client-openapi-v1.json) (OpenAPI 3.1). Signing in
administrators and managing users is another API: [Admin API](admin-api.md).

## Overview

A client does three things:

```mermaid
flowchart LR
    C[Your client]
    N[Nexus]
    M[Meety]
    C -- "1. requests: what is true, what the user wants" --> N
    N -- "2. event stream: something has changed" --> C
    C -- "3. opens the link to the meeting" --> M
    N -- "asks for a meeting" --> M
```

1. **Requests** tell the server what the user wants, and ask what is true now.
   The server alone decides the state of a call.
2. **The event stream** says that there is something to fetch. It never says
   what. So a lost event does no harm: the client asks again.
3. **The meeting** takes place in Meety. Nexus gives the client a link, and
   the client opens it in a browser or a web view. A client can also
   [show the conversation itself](#with-a-client-of-your-own).

## Try it in five minutes

You need a running Nexus (for example the [local installation](deployment.md#on-this-computer)),
two users and a code for each:

```bash
./nexus user create alice --name "Alice Berg"
./nexus user create bob --name "Bob Lindqvist"
./nexus code create alice
./nexus code create bob
```

### With the example client

[example-client.py](api/example-client.py) is a complete client in one file of
Python, without other packages. It follows the rules on this page.

```console
$ export NEXUS_URL=http://127.0.0.1:8090
$ python3 example-client.py sign-in 3AWD-G33T-AVCQ        # once for each user
kX0v…                                                     # the token of this device

$ NEXUS_TOKEN=<token of Bob> python3 example-client.py listen
Alice Berg calls (audio)
provisioning
ready
http://127.0.0.1:8080/conference/Sm4q…

$ NEXUS_TOKEN=<token of Alice> python3 example-client.py call bob     # in another terminal
connecting
ringing
provisioning
ready
http://127.0.0.1:8080/conference/Sm4q…
```

Both links lead into the same meeting.

With `--talk 30` at the end, the client takes part itself for 30 seconds instead of showing
the link. It plays a tone and says whom it hears. This needs LiveKit's package
(`pip install livekit==1.3.0`), but no sound card, and shows how to use
[media credentials](#with-a-client-of-your-own). The other side can be the example client or a browser:

```console
$ NEXUS_TOKEN=<token of Alice> python3 example-client.py call bob --talk 30
connecting
ringing
provisioning
ready
inside
hears Bob Lindqvist
left
```

### With curl

Sign in. The answer contains the token of the new device:

```bash
curl -X POST "$NEXUS_URL/api/v1/devices" -H "Content-Type: application/json" \
  -d '{"code":"3AWD-G33T-AVCQ","deviceName":"Terminal"}'
```

```json
{
  "device": { "id": "4a552f78-0a24-49ac-ab47-4dfce7cc44f1", "name": "Terminal" },
  "user": { "id": "4bf2f33e-e32f-4ead-b95d-ab0a4b9b5b2a", "loginName": "alice", "displayName": "Alice Berg" },
  "token": "kX0v…"
}
```

Find Bob, then call them:

```bash
curl "$NEXUS_URL/api/v1/users?search=bo" -H "Authorization: Bearer $TOKEN"

curl -X POST "$NEXUS_URL/api/v1/calls" -H "Authorization: Bearer $TOKEN" \
  -H "Content-Type: application/json" \
  -d "{\"requestId\":\"$(uuidgen)\",\"userId\":\"<ID of Bob>\",\"type\":\"video\"}"
```

Watch what Bob's device hears meanwhile:

```console
$ curl -N "$NEXUS_URL/api/v1/events" -H "Authorization: Bearer $TOKEN_OF_BOB"
event: sync
data: {}

event: call
data: {"revision":6}

event: heartbeat
data: {}
```

## Basics

**Address.** All requests begin with the address of Nexus and `/api/v1`, for
example `https://nexus.example.com/api/v1/me`. Outside your own machine, use
HTTPS only. Never send a token to another address, also not after a redirect.

**Format.** JSON in UTF-8, in both directions. Times are in UTC
(`2026-12-11T06:37:20.674+00:00`), IDs are UUIDs. Send
`Content-Type: application/json` with every body.

### Discovery document

`GET /.well-known/meety-nexus` says what a client needs to know before anything else. It is at the root of the
server's address (under its path prefix, if there is one), without signing in, and open to pages of other origins.
It says nothing about users.

```json
{
  "format": 1,
  "product": "meety-nexus",
  "server": { "version": "0.5.0", "commit": "6c7f2b4501" },
  "installation": { "name": "Example" },
  "apis": { "client": { "base": "/api/v1", "contract": "0.5", "oldest": "0.5" } },
  "clients": {
    "web": { "url": "https://nexus.example.com/" },
    "desktop": {
      "minimum": "0.2.0",
      "recommended": "0.2.1",
      "releases": "https://github.com/russlank/meety-nexus-desktop/releases",
      "downloads": [{ "platform": "windows-x64", "kind": "installer", "url": "https://…/meety-nexus-desktop-setup-0.2.1-x64.exe" }]
    }
  },
  "links": { "guide": "https://github.com/russlank/meety-nexus/blob/v0.5.0/doc/client-api.md" }
}
```

| Field | Meaning |
|---|---|
| `format` | The shape of this document. Format 1 only grows |
| `product` | Always `meety-nexus`. Check it first |
| `server.version`, `server.commit` | As in `GET /version` |
| `installation.name` | Only if the operator named the installation: show it when the server is added |
| `apis.client.base` | Path of the Client API below the server's address |
| `apis.client.contract` | The contract the server speaks: the `major.minor` of Nexus at the last change of the Client API |
| `apis.client.oldest` | The oldest contract that still works with it |
| `clients.web.url` | The web client |
| `clients.<kind>` | For `desktop`; `android` and `ios` are reserved. Missing: nothing to say about that kind |
| `minimum` | Older versions of this client do not work with this server |
| `recommended` | Older versions work; a newer one is there |
| `releases`, `downloads` | A page, and files with `platform`, `kind`, `url` and maybe `sha256`. HTTPS, or a path below the server's address |
| `links` | Further addresses by name, such as `guide` |

**It stays.** The address, `format: 1` and every field keep their name and meaning in every release and every
generation of the API, also before 1.0.0; so does `GET /version`. New fields may come: ignore what you do not know.
A change that removes something would come as `format: 2` beside format 1, never in its place. The shape is published
as a [JSON Schema](api/discovery-v1.schema.json).

**Caching.** `Cache-Control: public, max-age=300` and an `ETag`: keep it for 5 minutes, then ask with
`If-None-Match`, which answers `304` when nothing changed.

**Who is asking.** Send `Nexus-Client: <kind>/<version> contract=<major.minor>` with every request of the API, such
as `Nexus-Client: desktop/0.2.0 contract=0.5`. The server only counts requests by kind and contract, and logs it when
an event stream begins; it refuses nothing because of it.

### Signing in

There are no passwords. A **device** signs in once with a one-time code and
keeps a token.

```mermaid
sequenceDiagram
    participant O as Administrator, or another device of the user
    participant N as Nexus
    participant D as Your client
    O->>N: Create a code
    N-->>O: 3AWD-G33T-AVCQ
    O->>D: The person types it, or scans it
    D->>N: POST /devices (code, name of the device)
    N-->>D: Token
    Note over D: Store it safely. It is valid until the device is signed out
    D->>N: All other requests with Authorization: Bearer …
```

- A code works once. One from an administrator is valid for 24 hours, one from
  an own device or a mail for 10 minutes; the server can have other values.
- People may type it as they like: any case, with or without hyphens.
- The link to a code is `<address>/#code=3AWD-G33T-AVCQ`. An app can accept
  that link or its QR code, and take the address and the code from it. Show the address
  and let the person agree before you sign in.
- Store the token where the system keeps secrets, for example in the Keystore
  of Android or the keychain of macOS. Never write it to a log.
- The token does not expire. After `401` **with the type `sign-in-required`** it is of no use
  any more: delete it and ask for a new code. A `401` without this type comes from something between you
  and Nexus, such as a proxy. Keep the token and try again later.
- **Choose the token yourself**, so that a lost answer does no harm: send `token` with the code, 32 random
  bytes from the random generator of the system as base64url without padding (43 characters). Repeat the same request until there is
  an answer. It gives the same device, and nobody else can use the code again. Without `token` the
  server makes one; then a lost answer means asking for a new code.
- `GET /sign-in` says whether the server sends codes by e-mail (`byEmail`). Then let the person enter an
  address, send it to `POST /sign-in/email`, and ask for the code from the mail. The answer is always the same: do not
  say that the mail was sent, but that it comes **if** the address is known. A mail for another person signs in that person.
- A device that is signed in already cannot sign in again
  (`409 already-signed-in`). Sign out first: `DELETE /devices/current`.

**Invitations.** An administrator can invite a person who has no account yet. The link is
`<address>/#invite=3AWD-G33T-AVCQ`; the mail also has the code and the link as a QR code.
`POST /invitations/check` with the `code` says whether it can still be used, until when (`expiresAt`),
and which `email` the account gets. `POST /accounts` with the `code`, a `loginName`, an optional
`displayName` and the `deviceName` makes the account and signs in the device, like `POST /devices`:
the same `token` rules apply, a browser gets the cookie. A taken login name (`409 login-name-taken`)
leaves the invitation open for another one. An invitation works once.

**Pages in a browser** are different. Nexus' own page gets a cookie that
scripts cannot read, and no token. The browser must name Nexus' own address as
`Origin`, so pages at other addresses cannot use the API: there is no CORS. To
build a web client of your own, serve it and the API at the same address.

### Repeating requests

Networks fail at the worst moment, and then a client does not know whether a
request was carried out. **Every request of this API may be repeated,**
except [signing in](#signing-in) with a code without a `token` of your own, and creating a meeting:

- An action that was done already succeeds again and changes nothing.
- A start of a call carries a `requestId` that the client chooses. The same ID
  gives the same call. Choose it when the person presses the button, not when you send
  the request.

| Answer | What to do |
|---|---|
| None, or `502`, `503`, `504` | Repeat the same request, after 1, 2, 4, … seconds. Respect `Retry-After` |
| `429` | Wait as long as `Retry-After` says |
| `409` | Do not repeat. The answer says [what is true now](#problems) |
| `401` | With the type `sign-in-required`: stop, the device is signed out. Otherwise as without an answer |
| Other `4xx` | Do not repeat. Something is wrong with the request |

## The life of a client

This chapter puts the pieces together. It shows what a client does from the first contact to signing out, and what it
keeps on the way. The words **must**, **should** and **may** carry their usual meaning: a client that skips a *must*
loses data or misleads the person; a *should* makes it reliable and pleasant; a *may* is a choice.

The examples use `curl` with `$NEXUS_URL` and `$TOKEN`, and JavaScript for browsers, Node.js 20 or later, Deno and
React Native. The JavaScript shares one helper that follows [Repeating requests](#repeating-requests):

```js
const CONTRACT = '0.5'; // The contract of the Client API this client was written for.
const CLIENT = { kind: 'desktop', version: '0.2.0' }; // This client, as the discovery document names clients.
const urn = 'urn:meety-nexus:';

/** -1, 0 or 1 for versions like 0.5 or 0.2.3, by their numbers. */
function compare(left, right) {
  const [a, b] = [left, right].map((version) => version.split('.').map(Number));
  for (let index = 0; index < 3; index++) {
    const difference = (a[index] ?? 0) - (b[index] ?? 0);
    if (difference !== 0) return Math.sign(difference);
  }
  return 0;
}

class NexusError extends Error {
  constructor(status, type, body) {
    super(`${status} ${type}`);
    Object.assign(this, { status, type, body });
  }
}
class SignedOut extends Error {}
class ClientTooOld extends Error {}

const pause = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

/** One request, repeated after no answer, 502, 503, 504 and 429 as the server asks. */
async function nexus(server, method, path, { token, body, signal } = {}) {
  for (let attempt = 0; ; attempt++) {
    let answer;
    try {
      answer = await fetch(`${server}/api/v1${path}`, {
        method,
        signal,
        redirect: 'error', // Never send the token to another address.
        headers: {
          Accept: 'application/json',
          'Nexus-Client': `${CLIENT.kind}/${CLIENT.version} contract=${CONTRACT}`,
          ...(token ? { Authorization: `Bearer ${token}` } : {}),
          ...(body !== undefined ? { 'Content-Type': 'application/json' } : {}),
        },
        body: body === undefined ? undefined : JSON.stringify(body),
      });
    } catch (error) {
      if (signal?.aborted) throw error;
      await pause(Math.min(1000 * 2 ** attempt, 10_000)); // No answer: the same request again.
      continue;
    }
    if (answer.ok) return answer.status === 204 ? null : answer.json();
    const problem = await answer.json().catch(() => ({}));
    const type = problem.type ?? '';
    if (answer.status === 401 && type === `${urn}sign-in-required`) throw new SignedOut();
    if (answer.status === 410 && type === `${urn}client-too-old`) throw new ClientTooOld();
    if ([429, 502, 503, 504].includes(answer.status) || (answer.status === 401 && !type)) {
      const asked = Number(answer.headers.get('Retry-After'));
      await pause(asked > 0 ? asked * 1000 : Math.min(1000 * 2 ** attempt, 10_000));
      continue;
    }
    throw new NexusError(answer.status, type, problem); // 409 and other 4xx: do not repeat.
  }
}
```

```mermaid
stateDiagram-v2
    [*] --> Unknown: the person enters an address or scans a link
    Unknown --> SignedOut: it is a Nexus that this client fits
    Unknown --> [*]: not a Nexus, or too old or too new
    SignedOut --> Connected: sign in, keep the token, open the stream
    Connected --> Away: no network, sleep, background
    Away --> Connected: open the stream again, fetch after sync
    Connected --> Outdated: 410 client-too-old, or the server was updated
    Outdated --> [*]: the person updates the client
    Connected --> SignedOut: 401 sign-in-required, or signing out
    Away --> SignedOut: 401 sign-in-required
```

### First contact

Before anything else, check that the address is a Nexus, and one that this client fits. Do it when the person adds a
server, at every start of the client, and after `410 client-too-old`. The [discovery
document](#discovery-document) answers all of it without signing in.

```mermaid
sequenceDiagram
    participant C as Your client
    participant N as Address entered by the person
    C->>N: GET /.well-known/meety-nexus (no sign-in)
    alt Not a Nexus: no answer, not JSON, or product is not meety-nexus
        N-->>C: …
        Note over C: Say "This is not a Nexus." Store nothing
    else 404: a Nexus before 0.5
        C->>N: GET /version
        N-->>C: product "Meety Nexus", version
        Note over C: The server is older than the client
    else A Nexus
        N-->>C: server, apis.client, clients, installation
        Note over C: The rule: update, notice or fits
        alt update
            Note over C: Say "Update this app", with releases or downloads. Do not sign in
        else notice or fits
            C->>N: GET /api/v1/sign-in
            N-->>C: byEmail
            Note over C: Show the name of the installation and the ways to sign in
        end
    end
```

- **Normalize the address once:** `https://`, no trailing `/`, the path prefix if Nexus runs under one. Store it as
  the key of everything that belongs to this server.
- **The rule.** A client knows the contract it was written for (`0.5`) and its own version:
  - its contract is older than `apis.client.oldest`, or its version is below `clients.<kind>.minimum`: it does not
    work. Say "Update", with `releases` or `downloads`, and do not sign in;
  - its version is below `recommended`: it works; show a quiet notice;
  - its contract is newer than `apis.client.contract`: the server is older. Work, and hide what answers `404` without
    a type of Nexus;
  - no entry for its kind: the server has nothing to say about it.
- **Follow no redirects** with a token, and accept no address that is not HTTPS outside the own machine.

```bash
curl -s "$NEXUS_URL/.well-known/meety-nexus" | jq '{server, api: .apis.client, desktop: .clients.desktop}'
curl -s "$NEXUS_URL/api/v1/sign-in"    # {"byEmail":true}
```

```js
/** @returns the normalized address and what the rule says, or throws if it is no Nexus. */
async function firstContact(entered) {
  const url = new URL(entered);
  if (url.protocol !== 'https:' && !['localhost', '127.0.0.1'].includes(url.hostname)) {
    throw new Error('Use an https address.');
  }
  const server = `${url.origin}${url.pathname.replace(/\/+$/, '')}`;
  const answer = await fetch(`${server}/.well-known/meety-nexus`, { redirect: 'error' }).catch(() => null);
  if (answer?.status === 404) return beforeDiscovery(server);
  const about = answer?.ok ? await answer.json().catch(() => null) : null;
  if (about?.product !== 'meety-nexus') throw new Error('This is not a Nexus.');
  const fit = fits(about);
  if (fit.verdict === 'update') return { server, about, ...fit }; // Do not sign in.
  const { byEmail } = await nexus(server, 'GET', '/sign-in');
  return { server, about, ...fit, byEmail };
}

/** The rule of the discovery document for this client. */
function fits(about) {
  const api = about.apis.client;
  const release = about.clients[CLIENT.kind];
  const below = (limit) => limit !== undefined && compare(CLIENT.version, limit) < 0;
  const verdict =
    compare(CONTRACT, api.oldest) < 0 || below(release?.minimum) ? 'update'
    : below(release?.recommended) ? 'notice'
    : 'fits';
  return { verdict, serverOlder: compare(CONTRACT, api.contract) > 0, release };
}

/** A server before 0.5 has only /version. */
async function beforeDiscovery(server) {
  const info = await (await fetch(`${server}/version`, { redirect: 'error' })).json().catch(() => null);
  if (info?.product !== 'Meety Nexus') throw new Error('This is not a Nexus.');
  const { byEmail } = await nexus(server, 'GET', '/sign-in');
  return { server, verdict: 'fits', serverOlder: true, byEmail };
}
```

The client package `@meety-labs/nexus-client` has the same: `new Api({ baseUrl }).discovery()` and `fit(discovery,
kind, version)`.

### Signing in and what it gives

[Signing in](#signing-in) gives a token. Right after it, and after every `sync`, the client learns who it is and what
the server offers:

| Request | Gives | Fetch again |
|---|---|---|
| `GET /me` | The own device and user | When the revision grows |
| `GET /account` | Name, picture, e-mail, `features` (messages, files, presence), the own choices | When the revision grows |
| `GET /settings` | The settings of the user, with `version` | When `settingsVersion` in a [situation](#situation) differs |
| `GET /calls/current` | The situation: the current call, `revision`, `settingsVersion` | After `sync`, and after `call` with a higher revision |
| `GET /conversations` | The list, newest first, with unread counts | After `sync`, and after `conversations` |
| `GET /presence` | Who is online, if `features` has `presence` | After `sync`, and after `presence` |

Show only what `features` offers. A server without `messages` refuses every request about conversations.

Signing in with a token of your own, so a lost answer can be repeated:

```bash
TOKEN=$(head -c 32 /dev/urandom | base64 | tr '+/' '-_' | tr -d '=')
curl -s -X POST "$NEXUS_URL/api/v1/devices" -H "Content-Type: application/json" \
  -d "{\"code\":\"3AWD-G33T-AVCQ\",\"deviceName\":\"Terminal\",\"token\":\"$TOKEN\"}"
curl -s "$NEXUS_URL/api/v1/account" -H "Authorization: Bearer $TOKEN"
```

```js
function newToken() {
  const bytes = crypto.getRandomValues(new Uint8Array(32));
  return btoa(String.fromCharCode(...bytes)).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

async function signIn(server, code, deviceName, secrets) {
  const token = newToken();
  await secrets.save(server, token); // Before sending: a repeat after a lost answer needs the same token.
  const { device, user } = await nexus(server, 'POST', '/devices', { body: { code, deviceName, token } });
  const account = await nexus(server, 'GET', '/account', { token });
  return { token, device, user, features: account.features };
}
```

### Connected

While a client can be called it holds **one** event stream per server. Every event only says "something has changed";
the client then asks.

```mermaid
sequenceDiagram
    participant C as Your client
    participant N as Nexus
    C->>N: GET /events?stream=<random ID of this run>
    N-->>C: sync
    par after sync
        C->>N: GET /calls/current
        C->>N: GET /account, GET /me
        C->>N: GET /conversations
        C->>N: GET /presence
    end
    Note over C: Show what is true now
    loop While it is open
        N-->>C: heartbeat (every 5 s without other events)
        N-->>C: call {revision} → GET /calls/current if higher
        N-->>C: conversations {ids} → the list, and the changes of an open one among ids
        N-->>C: typing → show for about 6 s
    end
    Note over C: 12 s of silence: close it and open a new one with the same stream ID
```

The [rules for the stream](#events) hold: one fetch at a time and once more if news came meanwhile, the highest
revision wins, waits of 1 to 10 seconds with some chance in them.

```console
$ curl -N "$NEXUS_URL/api/v1/events?stream=$(uuidgen)" -H "Authorization: Bearer $TOKEN"
event: sync
data: {}

event: conversations
data: {"ids":["0193f1c2-…"]}
```

`EventSource` of browsers cannot send a token, so the example reads the stream with `fetch`. Nexus' own page uses its
cookie instead.

```js
/** Holds the stream until `signal` ends; calls `on(event, data)` for every event. */
async function follow(server, token, on, signal) {
  const stream = crypto.randomUUID(); // One per run: a new stream with it closes the old one.
  for (let attempt = 0; !signal.aborted; attempt++) {
    const watchdog = new AbortController();
    let silence;
    const alive = (ms) => {
      clearTimeout(silence);
      silence = setTimeout(() => watchdog.abort(), ms);
    };
    try {
      alive(5_000); // sync must come within 5 seconds.
      const answer = await fetch(`${server}/api/v1/events?stream=${stream}`, {
        headers: { Authorization: `Bearer ${token}`, Accept: 'text/event-stream' },
        signal: AbortSignal.any([signal, watchdog.signal]),
        redirect: 'error',
      });
      if (answer.status === 401) throw new SignedOut();
      if (!answer.ok) throw new Error(`stream ${answer.status}`);
      const reader = answer.body.pipeThrough(new TextDecoderStream()).getReader();
      let buffer = '';
      for (;;) {
        const { value, done } = await reader.read();
        if (done) break;
        buffer += value;
        let end;
        while ((end = buffer.indexOf('\n\n')) >= 0) {
          const block = buffer.slice(0, end);
          buffer = buffer.slice(end + 2);
          const event = /^event: (.*)$/m.exec(block)?.[1];
          const data = JSON.parse(/^data: (.*)$/m.exec(block)?.[1] ?? '{}');
          alive(12_000); // Any event, also heartbeat, shows the connection lives.
          if (event === 'sync') attempt = 0;
          if (event) on(event, data);
        }
      }
    } catch (error) {
      if (error instanceof SignedOut) throw error;
    } finally {
      clearTimeout(silence);
    }
    const wait = [1, 2, 4, 8, 10][Math.min(attempt, 4)] * 1000;
    await pause(wait * (0.5 + Math.random() / 2)); // Some chance, so not all clients return at once.
  }
}
```

What to do with the events:

```js
let revision = null;
const on = (event, data) => {
  switch (event) {
    case 'sync': revision = null; refreshAll(); break; // Whatever was known before.
    case 'call': if (revision === null || data.revision > revision) fetchSituation(); break;
    case 'conversations': fetchList(); for (const open of openConversations(data.ids)) open.catchUp(); break;
    case 'presence': fetchPresence(); break;
    case 'typing': showTyping(data); break;
    default: break; // heartbeat, and events this client does not know.
  }
};
```

`refreshAll`, `fetchSituation` and the others stand for the requests in the table above; each runs once at a time
and once more if it was asked again meanwhile.

### Following a conversation

A conversation on the screen is a window on its messages. The client reads the newest page once, and from then on
only what changed after the `position` of that page.

```mermaid
sequenceDiagram
    participant C as Your client
    participant N as Nexus
    C->>N: GET /conversations/{id}/messages
    N-->>C: messages (newest page), complete, position "57.0"
    Note over C: Keep the position with the messages
    N-->>C: event conversations {ids: [id]}
    C->>N: GET /conversations/{id}/changes?after=57.0
    N-->>C: messages, position "60.0", hasMore false, reset false
    Note over C: Replace by ID, keep the new position
    C->>N: GET /conversations/{id}/messages?before=12
    N-->>C: the page before, complete true
```

Take in an answer of `changes` like this:

```mermaid
flowchart TD
    A[Answer of changes] --> R{reset?}
    R -- yes --> D[Drop the messages and threads of this conversation] --> P[Read the newest page again]
    R -- no --> E[For each message]
    E --> T{threadId?}
    T -- none --> M[Conversation: replace or add by ID]
    T -- "a message" --> H[That thread, if it is open or kept: replace or add by ID]
    M --> F[Drop messages up to visibleAfter]
    H --> F
    F --> K[Keep the new position]
    K --> MORE{hasMore?}
    MORE -- yes --> A2[Ask again at once from the new position] --> A
    MORE -- no --> DONE[Done until the next event]
```

- **The position is a text of the server.** Keep it exactly as given, never compute it. It belongs to one
  conversation and one user.
- **A change older than the oldest message shown** stays aside until the page with that message is read; it must
  not make the history look complete.
- **Threads:** `GET /conversations/{id}/threads/{root}/replies` gives the replies and `root`, the message they
  answer, as it is now. Their changes come with the changes of the conversation; route them by `threadId`.
- **404** on any of these: the conversation is gone, or the own user is no longer in it. Drop everything of it.

```bash
curl -s "$NEXUS_URL/api/v1/conversations/$ID/messages" -H "Authorization: Bearer $TOKEN" \
  | jq '{complete, position, count: (.messages | length)}'
curl -s "$NEXUS_URL/api/v1/conversations/$ID/changes?after=57.0" -H "Authorization: Bearer $TOKEN" \
  | jq '{position, hasMore, reset, visibleAfter, ids: [.messages[].id]}'
curl -s "$NEXUS_URL/api/v1/conversations/$ID/threads/$ROOT/replies" -H "Authorization: Bearer $TOKEN"
```

```js
class FollowedConversation {
  messages = new Map(); // ID → message, of the conversation itself
  threads = new Map(); // ID of the root → Map of its replies, for threads that are kept
  position = null;
  complete = false;

  constructor(server, token, id) {
    Object.assign(this, { server, token, id });
  }

  async open() {
    const page = await nexus(this.server, 'GET', `/conversations/${this.id}/messages`, { token: this.token });
    this.messages = new Map(page.messages.map((message) => [message.id, message]));
    this.threads.clear();
    this.position = page.position;
    this.complete = page.complete;
  }

  /** After the event `conversations` names it, or after coming back. One at a time. */
  async catchUp() {
    if (this.position === null) return this.open();
    for (;;) {
      const path = `/conversations/${this.id}/changes?after=${encodeURIComponent(this.position)}`;
      const answer = await nexus(this.server, 'GET', path, { token: this.token });
      if (answer.reset) return this.open();
      for (const message of answer.messages) {
        const into = message.threadId === null ? this.messages : this.threads.get(message.threadId);
        into?.set(message.id, message);
        if (this.threads.has(message.id)) this.root(message); // The message of a thread changed.
      }
      for (const [id, message] of this.messages) {
        if (message.sequence <= answer.visibleAfter) this.messages.delete(id);
      }
      this.position = answer.position;
      if (!answer.hasMore) return;
    }
  }

  async older() {
    const oldest = Math.min(...[...this.messages.values()].map((message) => message.sequence));
    const page = await nexus(this.server, 'GET', `/conversations/${this.id}/messages?before=${oldest}`, {
      token: this.token,
    });
    for (const message of page.messages) {
      if (!this.messages.has(message.id)) this.messages.set(message.id, message); // A newer change wins.
    }
    this.complete = page.complete;
  }

  root(message) {} // Show the new state of the message of an open thread.
}
```

### Sending and editing

A message the person has sent must not get lost or come twice, whatever the network does.

```mermaid
sequenceDiagram
    participant P as Person
    participant C as Your client
    participant N as Nexus
    P->>C: Presses Send
    Note over C: Choose requestId now; keep text, files and requestId in the outbox
    C->>N: POST /conversations/{id}/messages (requestId, text)
    N--xC: no answer
    C->>N: the same request again
    N-->>C: 201 the message (sent once)
    Note over C: Remove it from the outbox, show the message
    P->>C: Edits it
    C->>N: PATCH …/messages/{m} (text, expectedContentRevision 1)
    alt Nobody changed it meanwhile
        N-->>C: the message, contentRevision 2
    else Changed elsewhere
        N-->>C: 409 edit-conflict, message as it is now
        Note over C: Show it, keep the person's draft; they decide and save again
    end
```

- **Files** are uploaded first (`POST …/attachments`), then sent with the message by their IDs. Upload before the
  person presses Send if you like; uploads not sent are removed after a day.
- A send in the outbox **should survive a restart** of the client: keep it on disk with its `requestId`, and send it
  again at the next start. Do not choose a new ID.
- `request-id-reused` means a bug: the ID was used for another message.

```bash
REQUEST=$(uuidgen)   # Once, when the person presses Send; the same for every repeat.
curl -s -X POST "$NEXUS_URL/api/v1/conversations/$ID/messages" -H "Authorization: Bearer $TOKEN" \
  -H "Content-Type: application/json" -d "{\"requestId\":\"$REQUEST\",\"text\":\"See you at ten.\"}"

curl -s -X PATCH "$NEXUS_URL/api/v1/conversations/$ID/messages/$MESSAGE" -H "Authorization: Bearer $TOKEN" \
  -H "Content-Type: application/json" -d '{"text":"See you at half past ten.","expectedContentRevision":1}'
```

```js
/** The outbox keeps what the person sent until the server has it, also across restarts. */
async function send(server, token, outbox, conversation, text, attachments = []) {
  const item = { requestId: crypto.randomUUID(), conversation, text, attachments };
  await outbox.add(item); // On disk, before the first attempt.
  return deliver(server, token, outbox, item);
}

async function deliver(server, token, outbox, item) {
  const { requestId, conversation, text, attachments } = item;
  const body = attachments.length > 0 ? { requestId, text, attachments } : { requestId, text };
  const message = await nexus(server, 'POST', `/conversations/${conversation}/messages`, { token, body });
  await outbox.remove(requestId);
  return message;
}

/** @returns the saved message, or the current one with `conflict: true` while the draft stays. */
async function edit(server, token, conversation, message, draft) {
  try {
    const body = { text: draft, expectedContentRevision: message.contentRevision };
    return await nexus(server, 'PATCH', `/conversations/${conversation}/messages/${message.id}`, { token, body });
  } catch (error) {
    if (error instanceof NexusError && error.type === `${urn}edit-conflict`) {
      return { ...error.body.message, conflict: true };
    }
    throw error;
  }
}
```

At every start, deliver what waits: `for (const item of await outbox.all()) await deliver(server, token, outbox, item);`.

### Away and back

Networks drop, computers sleep, phones put apps to the background. Nothing is lost on the server; the client only has
to ask again.

```mermaid
flowchart TD
    W[Away: no stream] --> B[Back: network, wake, foreground]
    B --> O[Open the stream with the same stream ID]
    O --> S[sync]
    S --> C1[GET /calls/current: a call that rang may be over]
    S --> C2["GET /calls: newMissed"]
    S --> C3[GET /conversations]
    S --> C4["changes?after= the kept position of an open conversation"]
    S --> C5[Send what waits in the outbox]
```

- **While away, stop presenting a call** once its `secondsLeft` is over: nobody else tells you.
- **A kept position stays valid** across reconnects and restarts of the client. If the view changed meanwhile, for
  example the person cleared the history on another device, `changes` answers `reset`.
- A device that cannot hold a stream can be woken: see [Wakes](#wakes).

```js
// Network back, computer awake, app in the foreground again:
window.addEventListener('online', () => restartStream()); // The same stream ID; do not wait 12 seconds.
document.addEventListener('visibilitychange', () => {
  if (document.visibilityState === 'visible') restartStream();
});
// After the stream's sync: GET /calls/current, GET /calls (newMissed), GET /conversations,
// catchUp() of the open conversations, then deliver the outbox.
```

### What a client keeps

| What | Keep | Where | Until |
|---|---|---|---|
| Address of the server | must | Settings | The person removes the server |
| Token | must | The secret store of the system; not in backups | `401 sign-in-required`, or signing out |
| Own user ID and device ID (`GET /me`) | must | With the address | Signing out |
| Stream ID | should | Memory | The end of this run of the client |
| Highest revision seen | must | Memory | `sync` (then accept the next state as it comes) |
| `settingsVersion` and the settings | should | Disk | A different `settingsVersion` |
| `features` of the account | must | Memory, disk may | The next `GET /account` |
| Current call | must | Memory only | The next situation |
| Link to the meeting, media credentials | must not | Memory only, never a log | Use, or the end of the call |
| List of conversations | should | Memory, disk may | The next `GET /conversations` |
| Messages of a conversation, with its `position` | should for the open one; may for others | Memory; disk may, always together with the position | `reset`, `visibleAfter`, `404` |
| Outbox: unsent messages with `requestId`, text and file IDs | must | Disk should | The answer of the server |
| Draft of a message or an edit, and `contentRevision` it began from | should | Memory, disk may | Sent, or given up |
| Pictures of people, by `picture` version | may | Disk | Never changes for a version; drop when unused |
| Downloaded files | may | Disk, only with the person's consent | The person's choice; a deleted message |
| The discovery document | should | Memory, disk may | 5 minutes (`max-age`), a new start, `410 client-too-old` |
| One-time codes, passwords of mail | must not | Nowhere | Use them once |

**Signing out, or `401 sign-in-required`:** delete the token and everything kept for this server and user, except
the address if the person wants to sign in again.

**What a client never needs to keep:** unread counts and the order of conversations (the server says them), the
state of a call after its end (ask the history), the events themselves.

### Staying compatible and up to date

Servers and clients are updated by different people at different times. A client should notice early, explain
itself, and know where an update comes from: the server says it.

```mermaid
flowchart TD
    S[Every start, and every new connection] --> D[GET /.well-known/meety-nexus]
    D --> R{The rule}
    R -- update --> UP[Say: Update this app. Show releases or downloads. Stop the requests that failed]
    R -- notice --> N[Work; a quiet notice with the downloads]
    R -- fits --> OK[Work normally]
    R -- "server older" --> OLD[Work; hide what answers 404 without a type of Nexus]
    ANY[Any request] -- "410 client-too-old" --> D
```

- **`410 client-too-old`** is the server's answer to a request in a form it no longer knows. Do not repeat it. Its
  `discovery` field names the document: read it again and apply the rule. Keep working where requests still succeed.
- **`404` without a type of Nexus** means that the server does not know this request: an older server. Hide the
  function.
- **Unknown fields, states and events** come with newer servers: ignore them (see [What may change](#what-may-change)).
- **A page that stays open for days,** like an installed web app, should compare `server.version` and `server.commit`
  at every new connection with those it started with, and reload when they differ: the server has been updated.
- **Updates come from `releases` and `downloads`.** The operator of the server may name a mirror of their own, also
  for installations without internet. Show the host before opening one, and check `sha256` where it is given. A
  client from a store follows the store instead.

```bash
curl -sI "$NEXUS_URL/.well-known/meety-nexus" | grep -iE '^(etag|cache-control)'
curl -s "$NEXUS_URL/.well-known/meety-nexus" | jq -r '.clients.desktop.downloads[] | "\(.platform) \(.kind) \(.url)"'
```

```js
let startedWith = null;
/** At every new connection. */
async function stillCompatible(server) {
  const about = await (await fetch(`${server}/.well-known/meety-nexus`, { redirect: 'error' })).json();
  const build = `${about.server.version}+${about.server.commit ?? ''}`;
  startedWith ??= build;
  return build === startedWith ? fits(about) : { verdict: 'server-updated' };
}

/** The file of an update, after the person saw where it comes from. */
async function download(server, file, agree) {
  const url = new URL(file.url.startsWith('/') ? `${server}${file.url}` : file.url);
  if (url.protocol !== 'https:' || !(await agree(url.host))) return null;
  const bytes = await (await fetch(url)).arrayBuffer();
  if (file.sha256) {
    const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', bytes));
    const hex = [...digest].map((byte) => byte.toString(16).padStart(2, '0')).join('');
    if (hex !== file.sha256) throw new Error('The file is not the one the server named.');
  }
  return bytes;
}

// Anywhere: a request in a form the server no longer knows.
try {
  await nexus(server, 'GET', `/conversations/${id}/messages`, { token });
} catch (error) {
  if (error instanceof ClientTooOld) showUpdate(fits(await (await fetch(`${server}/.well-known/meety-nexus`)).json()));
  else throw error;
}
```

## A call from beginning to end

```mermaid
sequenceDiagram
    autonumber
    participant A as Alice's client
    participant N as Nexus
    participant B as Bob's client
    participant M as Meety
    Note over A,B: Both have an open event stream
    A->>N: POST /calls (requestId, Bob, video)
    N-->>A: connecting, 20 s left
    N-->>B: event: call, revision 6
    B->>N: GET /calls/current
    N-->>B: connecting, Alice Berg, video
    Note over B: Shows the call and plays a tone
    B->>N: POST /calls/{id}/ringing
    N-->>A: event: call, revision 7
    A->>N: GET /calls/current
    N-->>A: ringing, 45 s left
    Note over A: Plays the waiting tone
    B->>N: POST /calls/{id}/accept
    N-->>B: provisioning
    N->>M: Create a meeting
    M-->>N: Link
    N-->>A: event: call
    N-->>B: event: call
    A->>N: GET /calls/current, then POST /calls/{id}/join
    N-->>A: ready, then the link
    B->>N: GET /calls/current, then POST /calls/{id}/join
    N-->>B: ready, then the link
    A->>M: Opens the link
    B->>M: Opens the link
    Note over A,M: They talk in Meety
    A->>N: POST /calls/{id}/hang-up
    N-->>B: event: call
    Note over A,B: The call is over. The meeting goes on until both have left it
```

If nobody hangs up, the call ends by itself when the meeting is over. That can be some minutes after both have left
it, so a client should still offer to hang up.

## States of a call

```mermaid
stateDiagram-v2
    [*] --> connecting
    [*] --> busy
    connecting --> ringing: a device reports that it rings
    connecting --> notified: a device reports that its system shows it
    notified --> ringing: a device reports that it rings
    connecting --> provisioning: accept
    notified --> provisioning: accept
    ringing --> provisioning: accept
    provisioning --> ready: the meeting exists
    connecting --> unavailable: 20 s
    notified --> missed: 45 s
    ringing --> missed: 45 s
    connecting --> declined: decline
    notified --> declined: decline
    ringing --> declined: decline
    connecting --> cancelled: cancel
    notified --> cancelled: cancel
    ringing --> cancelled: cancel
    provisioning --> cancelled: cancel, hang up
    provisioning --> failed: no meeting, or 30 s
    ready --> ended: hang up, meeting over, absent, or 4 h
```

| State | Show the caller | Show the recipient | Over |
|---|---|---|---|
| `connecting` | "Connecting…", no tone | Incoming call | |
| `notified` | "Notified…" and the waiting tone | Incoming call | |
| `ringing` | "Ringing…" and the waiting tone | Incoming call | |
| `provisioning` | "Preparing the meeting…" | The same on the device that accepted; "On another device" on others | |
| `ready` | A way into the meeting | The same | |
| `busy` | "… is in a call" | Missed call | ● |
| `unavailable` | "… cannot be reached" | Missed call | ● |
| `missed` | "No answer" | Missed call | ● |
| `declined` | "Declined" | | ● |
| `cancelled` | "Cancelled" | Missed call, if it was not accepted | ● |
| `failed` | `noFreeMeeting`: "No free meeting". `unavailable`: "The meeting could not be created" | The same | ● |
| `ended` | "Call ended" | "Call ended" | ● |

The times are defaults of the server. Do not build them in: `secondsLeft` says
how long the present state lasts if nothing happens.

A call looks like this, wherever it appears:

```json
{
  "id": "4e48ee7a-771f-455d-87d4-eca155b4251f",
  "version": 2,
  "type": "video",
  "role": "recipient",
  "state": "ringing",
  "otherUser": { "id": "4bf2f33e-e32f-4ead-b95d-ab0a4b9b5b2a", "displayName": "Alice Berg" },
  "secondsLeft": 44,
  "onThisDevice": false,
  "failure": null,
  "endReason": null
}
```

| Field | Meaning |
|---|---|
| `id` | Of the call. Not the one of the meeting |
| `version` | Grows with every state of this call. A lower one is out of date |
| `type` | `audio` or `video`: what the caller has in mind. With `audio` the meeting opens with the camera off |
| `role` | Of the own user: `caller` or `recipient` |
| `state` | See above. Treat an unknown one like "nothing to do" |
| `otherUser` | The other person |
| `secondsLeft` | Until the state ends by itself, counted from the request. `null` once the call is over |
| `onThisDevice` | This device started or accepted the call. Other devices of the user may join too (Join here) |
| `failure` | Only with `failed`: `noFreeMeeting` or `unavailable` |
| `endReason` | Only with `ended`: [why](#when-a-call-ends). `null` also for calls from before Nexus 0.4.0 |

Rules that help to understand what happens:

- **One call per user.** Whoever calls somebody who is in a call gets `busy`.
- **All devices ring, one accepts.** For the others the call has moved on.
- **Two who call each other** at the same moment with the same type meet in one
  call. The second start then answers with a call in the state `provisioning`.
- **A forgotten call** in the state `ready` blocks the next one
  (`409 in-a-call`). Ask the user, then start again with its ID as `endCall`.

### What each command does

The commands on a call (`POST /calls/{id}/{command}`) by state and role, and what the
deadline of a state does. The same table is in [call-states.json](api/call-states.json),
to build buttons from it; the tests check both against the rules of the server. Offer a
command only where it is not –.

<!-- call state table: generated by the tests -->

| State | Role | `ringing` | `notified` | `accept` | `decline` | `cancel` | `hang-up` | Deadline |
|---|---|---|---|---|---|---|---|---|
| `connecting` | caller | – | – | – | – | → `cancelled` | – | → `unavailable` |
| `connecting` | recipient | → `ringing` | → `notified` | → `provisioning` | → `declined` | – | – | → `unavailable` |
| `notified` | caller | – | – | – | – | → `cancelled` | – | → `missed` |
| `notified` | recipient | → `ringing` | *same* | → `provisioning` | → `declined` | – | – | → `missed` |
| `ringing` | caller | – | – | – | – | → `cancelled` | – | → `missed` |
| `ringing` | recipient | *same* | *same* | → `provisioning` | → `declined` | – | – | → `missed` |
| `provisioning` | caller | – | – | – | – | → `cancelled` | → `cancelled` | → `failed` (unavailable) |
| `provisioning` | recipient | – | – | *same* (accepting) | – | – | → `cancelled` | → `failed` (unavailable) |
| `ready` | caller | – | – | – | – | – | → `ended` (hungUp) | → `ended` (timeLimit) |
| `ready` | recipient | – | – | *same* (accepting) | – | – | → `ended` (hungUp) | → `ended` (timeLimit) |
| `declined` | recipient | – | – | – | *same* | – | – |  |
| `cancelled` | caller | – | – | – | – | *same* | *same* |  |
| `cancelled` | recipient | – | – | – | – | – | *same* |  |
| `ended` | caller | – | – | – | – | – | *same* |  |
| `ended` | recipient | – | – | – | – | – | *same* |  |

→ the next state; *same*: nothing changes, answered as done; –: `409 call-moved-on`. *Accepting*: only on the device that accepted, `409` on others.

<!-- end of the call state table -->

### When a call ends

The call and its meeting are kept in step: ending the call ends the meeting for everybody in it, and a meeting that is
over ends the call. `endReason` says why:

| `endReason` | What has happened |
|---|---|
| `hungUp` | One of the two has hung up |
| `meetingOver` | The meeting is over: everybody has left, or nobody came |
| `absent` | One of the two did not come within 2 minutes of `ready`, or left for a minute while the other was there |
| `timeLimit` | The call was `ready` for as long as the server allows, 4 hours by default |
| `other` | The operator or the server has ended the call, for example because a user was disabled |

Treat an unknown value like `other`. In every case leave the conversation; Meety ends it anyway.

- **The time limit** is in `secondsLeft` of a `ready` call. Say so 5 minutes before ("The call ends in 5 minutes.").
  An operator can switch the limit off; `secondsLeft` is `null` then.
- **Leaving is not hanging up.** A connection that is lost, or one device of several that leaves, ends nothing. A
  party counts as there while at least one of its connections is in the meeting.
- **Nexus decides only on what it has seen in the meeting,** and never because Meety does not answer. So an end can
  come some time after the moment it describes.

## Events

`GET /events` is a stream of
[Server-Sent Events](https://html.spec.whatwg.org/multipage/server-sent-events.html).
It stays open as long as the client can be called.

| Event | Data | The client |
|---|---|---|
| `sync` | `{}` | First event of every stream. Forgets the revision it knows and the answers it still waits for, and fetches `GET /calls/current` |
| `call` | `{"revision":44}` | Fetches `GET /calls/current` if the number is higher than the one it knows |
| `presence` | `{}` | Fetches `GET /presence`. Also after `sync`. Only servers whose `features` in `GET /account` contain `presence` send it |
| `conversations` | `{"ids":["…"]}` or `{}` | Something has changed in these [conversations](#conversations) of the user: fetch the list, and the changes of an open conversation if it is among `ids`. Without `ids` (more than 16 changed at once, or servers before 0.5.0) any may have changed. Also after `sync` |
| `typing` | `{"conversation":"…","user":"…","thread":null}` | A member is [typing](#conversations) in a conversation, or in the thread of a message (`thread`). Show it for about 6 seconds; it repeats while they type |
| `heartbeat` | `{}` | Nothing. It comes after 5 seconds without another event, so silence means that the connection is broken |

Ignore events that you do not know.

**The revision** is a number for each user. It grows with every change to the
calls, history, settings, account and devices of that user, and when somebody in their list or history changes name or picture. It is what makes a client
simple: whatever arrives in whatever order, the highest revision is true.

```mermaid
flowchart TD
    O[Open the stream] --> S{"sync within 5 s?"}
    S -- no --> W[Wait 1, 2, 4, 8, 10 s] --> O
    S -- yes --> F[Fetch the current state]
    F --> L[Listen]
    L -- "call, higher revision" --> F
    L -- heartbeat --> L
    L -- "silent for 12 s, or closed" --> W
    L -- "401" --> X[Signed out: stop]
    O -- "401" --> X
```

**Rules for clients:**

1. After `sync`, accept the first current state whatever its revision is. The server may have been restored from a backup.
2. One fetch at a time. If news arrive meanwhile, fetch once more. Repeat a fetch that has failed.
3. Replace the shown state only with a higher revision. `call` in the answer to an action, and an answer about one call, say something about that call only.
4. If the shown call is no longer the current one, fetch it once by its ID to see how it ended.
5. Close a stream that was silent for 12 seconds, or that sends no `sync` within 5 seconds, and open a new one. Wait up to 1 second before the first attempt, then about 1, 2, 4, 8 and 10 seconds, with some chance in it, so that not all clients come back at the same moment. Begin anew after a stream has sent `sync` and a heartbeat.
6. Respect `Retry-After`. After `401` with the type `sign-in-required`, stop and ask for a new sign-in.
7. Count `secondsLeft` from the moment of sending the request.
8. When that time is over, or the computer has slept, stop presenting the call until the server has said what is true. Without a connection nobody else tells you.
9. Choose a random ID and send it with every attempt, `/events?stream=<id>`. A new stream then closes the earlier one with the same ID. A server may not notice for many minutes that a connection is broken; without the ID, broken streams count towards the limit of 10 for each device.

These times are part of the protocol, not settings of the server.

**Phones** close connections of apps in the background: see [Apps for phones](#apps-for-phones).

## The meeting

`POST /calls/{id}/join` gives a link of this device's own when the call is `ready`:

```json
{ "url": "https://meet.example.com/join#CfDJ8…", "alsoElsewhere": false, "expiresInSeconds": 900 }
```

- **Open it at once** in a browser or a web view that may use the microphone
  and the camera. It enters without Meety's page for choosing devices, and
  can be used to enter for `expiresInSeconds` (15 minutes). A client that
  keeps it to open later asks for a new one before then, and after the
  computer has slept; a meeting already entered stays.
- **Say where it opens,** with `{ "onLeave": … }`, so that leaving the meeting goes back the right way:

  | Client | `onLeave` | Leaving |
  |---|---|---|
  | A window of its own, like Desktop's | `close` (default, also without a body) | The window closes |
  | A tab of a browser | `closeOrReturn` | The tab closes, or goes back to the web client |
  | An installed web app | `return` | Back to the web client |

  Nexus names the web client of this server as the way back, never another address. Back there, the
  client shows the call as Nexus says, and asks for a new link to enter again.
- **Each request is a new link and a connection of its own.** The same link
  opened again (a reload) is the same connection. Ask again for a new one
  when it has expired.
- **Treat it as a secret.** Whoever has it can enter the meeting as this user.
  Keep it in memory only, never in a log or a history. The part after `#`
  reaches no server.
- **Change nothing in it** and expect nothing of its form, except that it
  leads to the address of Meety.
- **After `503` the call is still `ready`.** Ask again after `Retry-After`. With `meeting-full` the meeting has no
  place now (`Retry-After: 10`): say so, and ask again until somebody leaves.
- **Every device of the two users gets it,** also one that did not take the call (Join here). While
  the user is in the meeting already, `alsoElsewhere` is `true` and the link enters with camera,
  microphone and sound off: say "You are also in this call on another device." That holds for the
  device that took the call too, and for a reload just after leaving, until Nexus sees the user gone.
- **Leaving** is Meety's: it ends this connection only. **Ending the call** (`hang-up`) ends the
  call and its meeting for both, and makes both free for the next one.

### Join from another device

`POST /calls/{id}/join-elsewhere` gives a personal link for a browser without Nexus, for example a
phone for sound while a computer shares its screen:

```json
{ "url": "https://meet.example.com/join#CfDJ8…", "expiresInSeconds": 300 }
```

- It enters as the same user, a connection of its own, with camera, microphone and sound off, after
  Meety's page for choosing devices. Leaving keeps the page open.
- Show it as text and QR code, **on request only**, and hide it when it expires. Say what it is:
  "Anyone with this link can join as you for 5 minutes." It is not an invitation.
- Opened twice, it is one connection: the later use replaces the earlier. After expiry, the other
  browser says to get a new link: make one on a Nexus device again.

### With a client of your own

An app that shows the conversation itself does not open the link. It asks for
**media credentials** and gives them to one of
[LiveKit's SDKs](https://docs.livekit.io/reference/):

```mermaid
sequenceDiagram
    participant A as Your client
    participant N as Nexus
    participant M as Media server
    Note over A,N: The call is ready
    A->>N: POST /calls/{id}/media-credentials
    N-->>A: serverUrl, accessToken
    A->>M: the SDK connects
    Note over A,M: Both talk
    A->>N: POST /calls/{id}/hang-up
    A->>M: the SDK disconnects
```

```json
{ "serverUrl": "wss://rtc.example.com", "accessToken": "eyJhbGciOi…", "expiresInSeconds": 300 }
```

It is another way into the same meeting, under the same conditions: the call is
`ready`, and the device is one of its two. The other person may use the link or
media credentials; neither notices a difference. Nothing else changes, so
`accept`, `hang-up` and the events work as before.

1. **Ask right before entering.** The credentials are for entering within
   `expiresInSeconds`; a connection that exists goes on after that. Keep them
   in memory only: whoever has them can enter the meeting as this user.
2. **Begin one attempt at a time.** Each request is a connection of its own:
   ask again only for a new attempt.
3. **After a short loss do nothing:** the SDK comes back by itself. After a final
   loss look at the call. If it is still `ready`, ask again and enter again.
4. **`DUPLICATE_IDENTITY` means that the same credentials entered elsewhere.**
   Say so, and enter again only when the person asks for it, with new ones.
5. **When the call has ended, leave:** see [When a call ends](#when-a-call-ends). Meety ends the meeting too.
6. **After `503` the call is still `ready`.** Ask again after `Retry-After`. If that does not
   help either, open the link.

Turn the camera on only in a call of the type `video`. Expect nothing of the
content of the token, or of the identities that LiveKit shows.

## All requests

"Signed in" is needed everywhere except for signing in. `401`, `429` and `503`
are possible in many places and not repeated here; see [Problems](#problems).

### Account and devices

| Request | Body → answer | Problems |
|---|---|---|
| `GET /sign-in` | → `byEmail`: the server sends codes by e-mail. Without signing in | |
| `POST /sign-in/email` | `address` → `202`, always. Without signing in | `invalid-email`, `switched-off` |
| `POST /devices` | `code`, `deviceName` (1 to 64 characters), optional `token` → `201` `device`, `user`, `token` | `code-not-valid`, `invalid-name`, `invalid-token`, `already-signed-in` |
| `POST /invitations/check` | `code` → `expiresAt`, `email` (or `null`): an invitation that can still be used. Without signing in | `code-not-valid` |
| `POST /accounts` | `code` of an invitation, `loginName`, optional `displayName`, `deviceName`, optional `token` → `201` like `POST /devices`. Without signing in | `code-not-valid`, `invalid-name`, `login-name-taken`, `invalid-token`, `already-signed-in` |
| `GET /me` | → `device`, `user` | |
| `GET /devices` | → `devices`: `id`, `name`, `enrolledAt`, `lastContactAt`, `connected`, `current` | |
| `PATCH /devices/{id}` | `name` → `204` | `invalid-name`, `device-not-found` |
| `DELETE /devices/{id}` | → `204`. Signs out that device at once | `device-not-found` |
| `DELETE /devices/current` | → `204`. Signs out this device | |
| `POST /devices/codes` | → `201` `code`, `url`, `secondsLeft`: a code for another device of the same user | |
| `GET /devices/current/notifications` | → `providers`: `id`, `options`, `registered`. The ways the operator has switched on to wake this device; often none | |
| `PUT /devices/current/notifications/{provider}` | `registration` → `204`. Wake this device for calls and messages | `provider-not-found`, `invalid-registration`, `registration-taken` |
| `DELETE /devices/current/notifications/{provider}` | → `204`. Stop waking this device, also for a provider that is switched off | |
| `GET /devices/current/news` | → `conversations` (the newest first, at most 20): `id`, `kind`, `sender` (of the newest), `count` (at most 99). New messages from others since this device was last connected, not read on any device, at most a day old. Never text, file names or names of groups | |

- Signing out any device also withdraws the unused codes of the user.
- `lastContactAt` can be up to an hour older than the truth. `connected` is exact.
- After the last device has signed out, only an administrator can let the user
  back in. Say so before.
- [Wakes](#wakes) reach a device that is not listening.

### The own account

| Request | Body → answer | Problems |
|---|---|---|
| `GET /account` | → `user`, `email`, `emailToConfirm`, `showsPresence`, `features`, `removesPhotoLocation`, `notifiesMessages` | |
| `PATCH /account` | `showsPresence`, `removesPhotoLocation`, `notifiesMessages` (each optional) → `204` | |
| `POST /account/email` | `address` → `202`. Sends a code to it | `invalid-email`, `switched-off`, `too-many-requests` |
| `POST /account/email/confirmation` | `code` from the mail → `204`. The address counts from now on | `code-not-valid`, `email-taken` |
| `DELETE /account/email/confirmation` | → `204`. Withdraws a new address that waits for its code. The present one stays | |
| `DELETE /account/email` | → `204`. Removes the address, and one that waits for its code | |
| `PUT /account/picture` | The file itself, `image/png` or `image/jpeg` → `picture` | `invalid-picture` |
| `DELETE /account/picture` | → `204` | |
| `GET /account/gravatar` | → a picture file that gravatar.com has for the own address. Changes nothing | `switched-off`, `picture-not-found`, `unavailable` |

- `features` says what this server offers: `email`, `gravatar`, `presence`, `meetings`, `invitations`. Hide the rest.
  Servers before 0.4.5 do not send `invitations`: treat it as `false`.
- Fetch the account again when the revision has grown.
- **A picture** has at most 64 KiB and 512 x 512 points. Cut it to a square of 256 x 256 in the client and encode it
  again: then the file is small enough, and places or other details in a photo do not leave the device.
- Ask for the Gravatar only when the person wants it, show it, and send it like any other picture.

### People

| Request | Body → answer | Problems |
|---|---|---|
| `GET /users?search=bo` | → `users`: `id`, `loginName`, `displayName`, `picture`. 2 to 64 characters of a name. Not the own user | `invalid-search` |
| `GET /directory` | → `users`, also with `canCall`: the personal list, by name | |
| `PUT /directory/{id}` | → `204`. Adds somebody | `user-not-found` |
| `DELETE /directory/{id}` | → `204`. Removes somebody, also if they were not in it | |
| `GET /presence` | → `users`: the IDs of those who are connected, as far as the own user may see it | |
| `GET /users/{id}/picture/{version}` | → the picture as a file | `picture-not-found` |

- `id` never changes; both names can. Store the ID.
- The list is private and gives no rights: everybody can call everybody.
- **Connected** are only people who are in the list of the own user, have the own user in theirs, and do not
  hide. Nothing is said about the others, so show "connected" or nothing, never "offline". It does not decide whether
  somebody can be called.
- `picture` is the version of a picture, or `null`. It is in every answer that names a person. Put it into the address to fetch the
  file. The file for a version never changes, so keep it. Without a picture, show the initials.
- Wait a moment while the person types (the web client: a quarter of a second) instead of searching with
  every letter. 60 searches a minute are allowed.

### Calls

| Request | Body → answer | Problems |
|---|---|---|
| `POST /calls` | `requestId`, `userId`, `type`, optional `endCall` → the [situation](#situation) | `invalid-call`, `user-not-found`, `in-a-call`, `request-id-reused` |
| `GET /calls/current` | → the situation | |
| `GET /calls/{id}` | → `call`, also if it is over | `call-not-found` |
| `POST /calls/{id}/ringing` | → the situation. This device has begun to present the call | `call-moved-on`, `call-not-found` |
| `POST /calls/{id}/notified` | → the situation. The system of this device shows the call while the app is closed, after a [wake](#wakes) | The same |
| `POST /calls/{id}/accept` | → the situation | The same |
| `POST /calls/{id}/decline` | → the situation. For all devices | The same |
| `POST /calls/{id}/cancel` | → the situation. Only the caller, until it is `ready` | The same |
| `POST /calls/{id}/hang-up` | → the situation. Both, from `provisioning` on | The same |
| `POST /calls/{id}/join` | `onLeave` (optional) → `url`, `alsoElsewhere`: a link of this device's own. See [The meeting](#the-meeting) | `call-moved-on`, `call-not-found`; `busy`, `unavailable` |
| `POST /calls/{id}/join-elsewhere` | → `url`, `expiresInSeconds`: a personal link for another browser. See [Join from another device](#join-from-another-device) | The same; `429` |
| `POST /calls/{id}/media-credentials` | → `serverUrl`, `accessToken`, `expiresInSeconds`. See [With a client of your own](#with-a-client-of-your-own) | The same; `busy`, `unavailable` |

**`ringing` is a promise** to the caller that somebody can notice the call: it
is on a visible page, it can be heard, or the system shows it. Do not send it
before that is true. **`notified`** says less: only the system shows the call,
because a wake has reached a closed app. It gives the call the time of ringing,
and the caller sees the difference. Send `ringing` as soon as the app presents
the call; a later `notified` changes nothing.

#### Situation

Every answer about the present contains the same fields. `current` is what the
client should show; `call` is the call that the request was about, and is
missing in `GET /calls/current`:

```json
{
  "revision": 8,
  "settingsVersion": 1,
  "current": null,
  "call": { "id": "4e48ee7a-…", "version": 3, "state": "cancelled", "…": "…" }
}
```

### Meetings without a call

| Request | Body → answer | Problems |
|---|---|---|
| `POST /meetings` | Nothing, or `startsAt`, `endsAt`, `mailMe`, `invite` → `201` `url`, and `startsAt`, `endsAt`, `mailedTo` if given | `invalid-meeting`, `invalid-email`, `email-required`, `switched-off`, `no-free-meeting`, `unavailable`, `too-many-requests` |

An ordinary meeting of Meety: whoever has the link can enter, also without an account. Nexus keeps
nothing of it: show the link at once, let the person copy it, and do not store it. The meeting does not make the user busy, and it ends by itself
when nobody is in it. Do not repeat the request by itself after a lost answer: that makes a second meeting.

**For later:** with `startsAt` and `endsAt` (ISO 8601 with the offset of the person, at most 12 hours apart and at most
90 days ahead) the link opens the meeting from 15 minutes before the start until the end. Nothing is created before.
The link cannot be withdrawn or changed: say so before it is passed on. Meety plans meetings only with its signing
secret; without it the answer is `switched-off`.

**By mail:** `mailMe: true` sends the link to the own confirmed address, `invite` to at most 10 addresses with it, if
`features.invitations` is `true`. A planned meeting comes with a calendar file. The mails show the times in the offset
of `startsAt`. Each user may send a limited number of mails to others in a day.

```json
{ "startsAt": "2027-01-14T09:30:00+01:00", "endsAt": "2027-01-14T10:30:00+01:00", "mailMe": true, "invite": ["guest@example.com"] }
```

### Conversations

Private conversations with messages, between two users (`direct`) or in a group. Only members see a conversation; to
everybody else every request about it answers `404 conversation-not-found`, whether it exists or not. Servers whose
`features.messages` in `GET /account` is `false` answer `403 switched-off`; hide conversations then.

| Request | Body → answer | Problems |
|---|---|---|
| `GET /conversations` | → `conversations`, `next`. The most recently active first, 50 at a time; `after={next}` for more | `invalid-conversation` |
| `POST /conversations` | `kind` `direct` with `with` (a user ID), or `kind` `group` with `name`, `members`, `history` → `201` the conversation. A pair has one direct conversation: asking again answers `200` with it | `invalid-conversation`, `invalid-name`, `user-not-found`, `too-many-members`, `too-many-requests` |
| `GET /conversations/{id}` | → the conversation with all `members` | `conversation-not-found` |
| `PATCH /conversations/{id}` | `name` (`""` removes it), `history` → `204`. Owners of a group | `invalid-name`, `owners-only`, `direct-conversation` |
| `DELETE /conversations/{id}` | → `204`. Deletes it for everybody, with its messages: owners of a group, either member of a direct conversation | `owners-only` |
| `PUT /conversations/{id}/cleared` | `upTo` (a sequence) → `204`. Clears the history for the own user, on all devices | `invalid-conversation` |
| `POST /conversations/{id}/members` | `users` → `204`. Owners of a group | `user-not-found`, `too-many-members`, `owners-only`, `direct-conversation` |
| `PATCH /conversations/{id}/members/{user}` | `role` `owner` or `member` → `204`. Owners; the last owner stays one | `user-not-found`, `owners-only` |
| `DELETE /conversations/{id}/members/{user}` | → `204`. Owners remove others, everybody can leave | `owners-only`, `direct-conversation` |
| `GET /conversations/{id}/messages` | → `messages` (oldest first), `complete`, `position`. The newest page of the conversation, without replies; `before={sequence}` for older ones; `limit` up to 100. An answer stays below 2 MiB: a page then has fewer messages and `complete` `false` | `invalid-conversation`, `client-too-old` |
| `GET /conversations/{id}/threads/{root}/replies` | → `root` (the message as it is now), `messages` (its replies, oldest first), `complete`, `position`. `before` and `limit` as above | `invalid-conversation`, `message-not-found` |
| `GET /conversations/{id}/changes?after={position}` | → `messages`, `position`, `hasMore`, `reset`, `visibleAfter`. Every message and reply that changed after the position; `limit` up to 200, also without it | `invalid-conversation` |
| `POST /conversations/{id}/messages` | `requestId`, `text` (with files it may be left out), optional `threadId` (a reply), optional `attachments` (IDs of uploads) → `201` the message, `Location` its address | `invalid-message`, `message-not-found`, `nested-thread`, `person-removed`, `request-id-reused`, `attachment-not-found`, `too-many-attachments`, `files-unavailable`, `too-many-requests` |
| `PATCH /conversations/{id}/messages/{message}` | `text`, `expectedContentRevision`, optional `attachments` (all files afterwards) → the message. Its author only | `invalid-message`, `message-not-found`, `not-the-author`, `person-removed`, `precondition-required`, `edit-conflict`, `attachment-not-found`, `too-many-attachments`, `files-unavailable` |
| `DELETE /conversations/{id}/messages/{message}` | → `204`. Its author only; it keeps its place without text and files | `message-not-found`, `not-the-author` |
| `PUT /conversations/{id}/messages/{message}/reactions` | `emoji`, `on` (`true` or `false`) → the message. Every member; repeating it changes nothing | `invalid-reaction`, `message-not-found`, `person-removed`, `too-many-reactions`, `too-many-requests` |
| `POST /conversations/{id}/typing` | optional `threadId` → `204`. Nothing is saved; the other members get the event `typing` | `message-not-found`, `too-many-requests` |
| `PUT /conversations/{id}/read` | `upTo` (a sequence) → `204`, on all devices of the user | `invalid-conversation` |
| `POST /conversations/{id}/attachments?name={name}` | the file as the body, raw bytes, its type as `Content-Type` → `201` the file with `locationRemoved`, `Location` its download. With `removesPhotoLocation`, the location is removed from JPEG, PNG and WebP | `invalid-attachment`, `file-too-large`, `quota-exceeded`, `attachment-refused`, `storage-full`, `files-unavailable`, `switched-off`, `too-many-requests` |
| `GET /conversations/{id}/attachments/{attachment}` | → the bytes, as a download; `inline=true` shows a picture, sound or video. One `Range` → `206`, outside the file `416`; `If-None-Match` with its `ETag` → `304`; `If-Range` too | `attachment-not-found`, `attachment-lost`, `files-unavailable`, `switched-off` |
| `DELETE /conversations/{id}/attachments/{attachment}` | → `204`. Takes back an own upload that was not sent | `attachment-not-found`, `switched-off` |

```json
{
  "id": "0193f1c2-7c4e-7a10-9f3e-5b2d1c0a9e88", "sequence": 42,
  "author": { "id": "4bf2f33e-e32f-4ead-b95d-ab0a4b9b5b2a", "loginName": "alice", "displayName": "Alice Berg", "picture": null },
  "kind": "text", "text": "See you at ten.", "createdAt": "2026-12-21T09:58:02.114+00:00",
  "editedAt": null, "deletedAt": null, "changedIn": 57, "contentRevision": 1,
  "threadId": null, "replies": 2, "lastReplyAt": "2026-12-21T10:03:40.551+00:00",
  "reactions": [{ "emoji": "👍", "count": 2, "mine": true, "users": ["4bf2f33e-e32f-4ead-b95d-ab0a4b9b5b2a", "9d1c5e70-3a8b-4f0e-b7a2-6c2f1e8d4b13"] }],
  "attachments": [{ "id": "0193f1c2-6a01-7b22-8c11-2f4e5d6a7b8c", "name": "plan.png", "contentType": "image/png", "size": 48213, "width": 800, "height": 600, "available": true, "inline": true }]
}
```

- **Plain text only.** Show `text` as text, never as markup; keep its line breaks. 1 to 4000 characters.
- **Sending:** choose a new `requestId` for each message, and repeat it after a lost answer. The same ID with the same
  conversation, thread, text and files answers with the message as it is now, so nothing is sent twice: edited if it was
  edited meanwhile, deleted if it was deleted. Anything else is `request-id-reused`.
- **Editing:** send the `contentRevision` that the edit began from as `expectedContentRevision`. It grows with each
  change of text or files and with the deletion, not with reactions or replies. If the message changed meanwhile, the
  answer is `409 edit-conflict` with the message as it is now in `message`: show it, and keep what the user wrote.
- **Order:** `sequence` is the place of a message: 1, 2, 3 in each conversation. Show messages in this order, not by time.
- **Catching up:** keep `position` of the first page as it is. After the event `conversations` that names it (or no
  conversation), or `sync`, ask `changes?after={position}`: it returns every message and reply that is new, edited or
  deleted since, or has other reactions, files or replies, and the next `position`. Replace messages by `id`; a message
  with `threadId` belongs to that thread, the others to the conversation. Drop those up to `visibleAfter`. With `hasMore`
  ask again at once: what changed together always comes in one answer. With `reset` the own view is another one, for
  example after clearing on another device: drop the messages of the conversation and its threads, and load the newest
  page again.
- **Older messages:** `before={sequence of the oldest shown}` until `complete` is `true`.
- **Old clients:** `messages?since=` and `messages?thread=` answer `410 client-too-old`. Tell the user to update.
- **Unknown kinds:** later servers may add a `kind` besides `text`. Show such a message as not supported by this version,
  and do not fail.
- **History of new members:** a group's `history` is `joined` (members see what is written after they join) or `all`.
  It applies to later members only. A member sees messages after `visibleAfter`; leaving and coming back is joining again.
- **Owners:** the creator of a group is its owner. When the last owner leaves, the member who has been in it longest
  becomes owner; when the last member leaves, the conversation is deleted with its messages.
- **Removed users:** when an administrator deletes an account, its messages and reactions stay with a person whose
  `removed` is `true`, whose name is `Removed user` and whose `loginName` is empty; show your own text for it if you like.
  It leaves its groups (a group without another owner gets all its members as owners) and stays the other person of its
  direct conversations, which can then be read but not written in (`person-removed` for new messages, edits and
  reactions; deleting an own message and clearing the own history still work). It is never found, listed or
  called, and its login name is free for a new account.
- **What a conversation says:** in the list, each has `id`, `kind`, `name` (of a group, or `null`: then the others
  name it), `others` (up to three other members, the earliest first), `members` (how many, with the own user), `role`
  (of the own user), `last` (the newest message the own user can see, or `null`), `unread`, `readUpTo` (the sequence
  the own user has read, on any device), `version` (grows with every change) and `activeAt` (of the newest message, or
  of the creation). `GET /conversations/{id}` has `id`, `kind`, `name`, `history`, `role`, `members` (each with `user`,
  `role` and `joinedAt`, the earliest first), `visibleAfter`, `readUpTo`, `lastSequence` (of the newest message, `0`
  before the first), `version` and `createdAt`.
- **Deleting and clearing:** `DELETE` takes the conversation away for all members, with its messages, threads and
  reactions; their clients get the event `conversations`, and afterwards every request about it answers `404`. A direct
  conversation can then be opened again, empty. `PUT /cleared` with the `sequence` of the newest message shown hides
  that message and the older ones, with their threads, from the own user only, and counts them as read; the others keep
  theirs. It only moves forward and raises `visibleAfter`: after the event `conversations`, drop the messages up to it.
  Later replies in a hidden thread stay hidden too: they come in no `changes` and no news. Repeating a send that was
  hidden since answers `message-not-found` and sends nothing.
- **Read:** `PUT /read` with the `sequence` of the newest message seen. It only moves forward and counts for all devices;
  `unread` in the list counts the messages of others after it, at most 99.
- **Threads:** a reply has `threadId`, the message of the conversation it answers; threads have one level. The
  conversation (`messages`) has no replies; its messages show `replies` and `lastReplyAt`, and a new reply changes them,
  so `changes` brings the message again. `threads/{id}/replies` has the replies, with `before` as above, and `root`, the
  message they answer as it is now, with its `replies`: show it from there. The changes of a thread come with those of
  the conversation. Replies neither move the conversation up in the list nor count as unread.
- **Reactions:** each member puts each emoji once on a message; `reactions` lists them in the order they were first
  put there, with `count`, whether the own user did (`mine`) and the IDs of the first 10 who did. One emoji per
  request, with its modifiers (skin tone, flag, keycap); at most 20 different ones on a message. A change of reactions
  is a change of the message, so `changes` brings it again; it is no news of the conversation. Deleted messages have none.
- **Typing:** while the user types, send `POST /typing` at most every 3 seconds, with `threadId` in a thread. Show
  "… is typing" for about 6 seconds after the last `typing` event of a member, and stop when their message arrives.
- `author` is `null` when that account was deleted.

#### Files

Servers with `features.attachments` in `GET /account` take files with messages; it gives `maxFileBytes`,
`maxPerMessage` and `quotaBytes`. Without it, hide everything about files.

1. **Upload** each file: `POST /conversations/{id}/attachments?name={file name}` with the bytes as the body and the
   type of the file as `Content-Type`. The answer is the file with its `id`. Until it is sent only the own user sees
   it; files not sent within a day are removed, and `DELETE` takes one back at once.
2. **Send** the message with `attachments`: the IDs, at most `maxPerMessage`. With files `text` may be empty. A file
   belongs to one message; deleting the message deletes its files.
3. **Edit** the files of an own message with `attachments` in `PATCH …/messages/{message}`: the IDs it keeps and new
   uploads. Files left out are deleted and cannot come back. Without `attachments` the files stay. The text may be
   empty while files stay.

- **Showing:** `attachments` of a message come in the order of their upload. Pictures have `width` and `height`
  when the server could read them, so the space can be kept before they load. Show `name` and `size`, never trust the
  name for anything else.
- **Downloading:** `GET …/attachments/{attachment}` with the token or the cookie of the browser, so a plain link or an
  `<img>`, `<video>` or `<audio>` works on the own page. It comes as a download; with `inline=true` the files with
  `inline: true` come to be shown or played: PNG, JPEG, GIF and WebP pictures, and sound and video of the types that
  browsers play (such as MP4, WebM, Ogg, MP3, WAV). Other types always come as a download, with rules that keep the
  page from running anything in them.
- **Lost files:** if the server lost the bytes of a file, it stays in the message with `available: false`, and
  downloading answers `410 attachment-lost`. Show it greyed, without a link. A message whose file is found lost
  changes, so `changes` brings it again.
- **Quota:** all files of a user, sent or not, count towards `quotaBytes`, from the start of an upload. Files of
  deleted messages and conversations stop counting. Send `Content-Length`: without it the upload holds `maxFileBytes`
  until it ends, so a small file can be refused near the quota.
- **Several files:** upload two at a time at most; more may be refused with `429 too-many-requests`, which another
  attempt after `Retry-After` can pass, as nothing was kept.
- **Unavailable:** `503 files-unavailable` means the operator's file store cannot be used at the moment; messages
  still work. Try again later.

### History

| Request | Body → answer | Problems |
|---|---|---|
| `GET /calls` | → `revision`, `calls`, `more`, `newMissed`. The newest first, at most 50. `missed=true` for missed ones only, `before={id}` for older ones | |
| `POST /calls/seen` | `revision` → the situation. The missed calls are not new any more, on any device | `history-changed` |
| `DELETE /calls` | → the situation. Clears the own history, on all devices. `revision={number}` is optional | `history-changed` |

```json
{
  "revision": 8,
  "calls": [
    {
      "id": "4e48ee7a-771f-455d-87d4-eca155b4251f",
      "type": "video", "role": "recipient", "state": "cancelled",
      "missed": true, "new": true,
      "startedAt": "2026-12-11T06:37:20.674+00:00",
      "otherUser": { "id": "4bf2f33e-e32f-4ead-b95d-ab0a4b9b5b2a", "displayName": "Alice Berg", "picture": null },
      "canCall": true, "failure": null, "endReason": null
    }
  ],
  "more": false,
  "newMissed": 1
}
```

- **Missed** is a call that the user did not get to answer: nobody reacted, no
  device was reachable, the user was in another call, or the caller gave up. A
  declined call is not missed. The server decides this, so all clients agree.
- **Calling back** is an ordinary start with `otherUser.id` and the same
  `type`. `canCall` says whether it makes sense.
- **Nothing disappears unseen.** Name the `revision` of the history that is on the
  screen when the user has seen or clears it. If something has changed since,
  the answer is `409 history-changed` and nothing happens: show the history
  again first.
- `otherUser` is `null` if that person was removed.
- The history does not say how long people talked. Nexus does not know it.
- Fetch the first page again when the revision has grown and no call is going on.

### Events and server

| Request | Answer |
|---|---|
| `GET /events?stream={id}` | The [stream](#events). `429 too-many-streams` if the device has 10 already |
| `GET /version` | `product`, `version`, `commit`. At the root, without `/api/v1` and without signing in |
| `GET /.well-known/meety-nexus` | The [discovery document](#discovery-document). At the root, without signing in |

## Settings of a user

A user has the same settings on all devices: pairs of a key and a text. Nexus
stores them without knowing what they mean, so a client can add its own ones
without a change to the server.

| Request | Body → answer | Problems |
|---|---|---|
| `GET /settings` | → `version`, `settings` | |
| `PATCH /settings` | `settings` with what changes; `null` removes one → `version`, `settings` | `invalid-settings` |

```bash
curl -X PATCH "$NEXUS_URL/api/v1/settings" -H "Authorization: Bearer $TOKEN" \
  -H "Content-Type: application/json" -d '{"settings":{"ring.sound":"off"}}'
```

```json
{ "version": 1, "settings": { "ring.sound": "off" } }
```

| Key | Values | Meaning |
|---|---|---|
| `ring.sound` | `on`, `off` | Whether incoming calls make a sound. Missing means `on`. All clients respect it |
| `web.ringtone` | `classic`, `chime`, `soft` | Tone of the web client |
| `message.sound` | `on`, `off` | Whether a new message from somebody else makes a sound. Missing means `on`. All clients respect it |
| `web.messagetone` | `pop`, `ding`, `knock` | Sound of the web client for new messages |

1. Ignore keys that you do not know. Never remove or rewrite them: they belong to another client.
2. Treat a value that you do not know as if the setting were missing. It may come from a newer version.
3. A setting that only your client understands begins with its name, for example `android.`. A setting for all clients has no such beginning and is listed here.
4. Fetch the settings again when `settingsVersion` differs from the version you have. It is in every [situation](#situation).
5. Store no secrets there. Every device of the user can read them.

A key has up to 64 characters (`A`–`Z`, `a`–`z`, `0`–`9`, `.`, `_`, `-`) and
begins with a letter. A value has up to 2048 characters. A user has up to 200
settings. All named settings are changed, or none.

## Problems

A refusal has the type `application/problem+json`:

```json
{
  "type": "urn:meety-nexus:code-not-valid",
  "title": "The code is not valid. Ask for a new one.",
  "status": 400,
  "traceId": "00-2a0ff3da2ecaf2fa8a846bc721fcd4bd-ab66bff737504f33-02"
}
```

**Decide by `type`, never by `title`:** the text is for developers and may change.
Show people a text of your own. `traceId` helps the operator to find the request in the log.

| `type` after `urn:meety-nexus:` | Status | Meaning |
|---|---|---|
| `sign-in-required` | 401 | No valid token. The device was signed out, or never signed in |
| `code-not-valid` | 400 | Unknown, used, replaced, withdrawn or expired. The answer does not say which |
| `already-signed-in` | 409 | This request carries a valid token. Sign out first |
| `login-name-taken` | 409 | Another user has this login name, in any case. The invitation stays open |
| `invalid-name` | 400 | A name has 1 to 64 visible characters |
| `device-not-found` | 404 | The own user has no such device |
| `invalid-search` | 400 | Search for 2 to 64 characters |
| `user-not-found` | 404 | No such user, or they were disabled |
| `invalid-call` | 400 | A field is missing |
| `call-not-found` | 404 | There is none with this ID, or it belongs to others |
| `call-moved-on` | 409 | Somebody was faster, or time was up. Look at `call` |
| `in-a-call` | 409 | The own user is in another call. Look at `current` |
| `request-id-reused` | 409 | The ID belongs to a start or a message with other data. Choose a new one for each wish |
| `provider-not-found` | 404 | The operator has not switched on this way of waking devices |
| `invalid-registration` | 400 | The provider cannot use the registration |
| `registration-taken` | 409 | A device of another user has the same registration. Make a new one, for example a new push subscription |
| `history-changed` | 409 | Newer than what the user has seen. Fetch it again |
| `invalid-settings` | 400 | A key or a value breaks the rules |
| `foreign-origin` | 403 | The request comes from a web page at another address |
| `too-many-requests` | 429 | Wait as long as `Retry-After` says |
| `too-many-streams` | 429 | The device has 10 open streams |
| `invalid-token` | 400 | The token is not 32 bytes as base64url, or a browser has sent one |
| `invalid-email` | 400 | Not an e-mail address like `name@example.com` |
| `email-taken` | 409 | Another user has confirmed this address |
| `invalid-picture` | 400 | Not PNG or JPEG, or too large |
| `picture-not-found` | 404 | None, or not this version any more |
| `switched-off` | 403 | The operator has switched this off |
| `invalid-meeting` | 400 | Times that do not fit together, more than 10 addresses, or more addresses of others than a day allows |
| `email-required` | 409 | Mail to the own address needs a confirmed address |
| `no-free-meeting` | 503 | Meety has no place for another meeting. Try later |
| `busy`, `unavailable` | 503 | Nothing was changed. Repeat after `Retry-After` |
| `meeting-full` | 503 | The meeting of the call has no place now (join, join elsewhere, media credentials). Say so; repeat after `Retry-After` |
| `result-unknown` | 503 | The change was saved, or not. Repeat the same request, or look |
| `conversation-not-found` | 404 | There is no such conversation, or the own user is not in it. The answer does not say which |
| `invalid-conversation` | 400 | A field is missing or does not fit, for example a `position` that is not one |
| `invalid-message` | 400 | The text is empty, longer than 4000 characters or has control characters, or `requestId` is missing |
| `message-not-found` | 404 | No such message in this conversation that the own user can see, or it is deleted |
| `not-the-author` | 409 | Only the author can change a message |
| `precondition-required` | 428 | An edit without `expectedContentRevision` |
| `edit-conflict` | 409 | The message changed since the edit began. `message` has it as it is now |
| `client-too-old` | 410 | The client asks in a form that this server no longer knows. Update it. `discovery` names the [document](#discovery-document) that says how |
| `nested-thread` | 409 | Threads have one level: reply to the message of the conversation, not to a reply |
| `person-removed` | 409 | The other person of this direct conversation was removed: it can be read, not written in |
| `invalid-reaction` | 400 | `emoji` is not one emoji, or `on` is missing |
| `too-many-reactions` | 409 | The message has 20 different emoji already; the ones it has can still be added |
| `owners-only` | 409 | Only owners can do this, and the last owner stays one |
| `direct-conversation` | 409 | A direct conversation has always the same two members and no name |
| `too-many-members` | 409 | The group would have more members than the server allows (100 by default) |
| `invalid-attachment` | 400 | `name` is missing or has no visible characters |
| `attachment-not-found` | 404 | No such file that the own user can see, or one to send that is not an own upload, not finished, or sent already |
| `attachment-lost` | 410 | The server does not have the bytes of the file any more |
| `attachment-refused` | 422 | The operator does not accept this file; `title` says why |
| `too-many-attachments` | 409 | More files than a message may have |
| `file-too-large` | 413 | Larger than `maxFileBytes` |
| `quota-exceeded` | 409 | The files of the user would take more than `quotaBytes` |
| `storage-full` | 507 | The server has no room for the file |
| `files-unavailable` | 503 | The file store cannot be used at the moment; messages still work |

**`409` about a call is no error.** Somebody else was first. The answer
contains the same fields as a success, so continue with them:

```json
{
  "type": "urn:meety-nexus:call-moved-on",
  "title": "The call has moved on.",
  "status": 409,
  "revision": 8,
  "settingsVersion": 0,
  "current": null,
  "call": { "id": "4e48ee7a-…", "version": 3, "role": "recipient", "state": "cancelled", "…": "…" }
}
```

Be ready for answers without such a `type`: a reverse proxy may answer instead
of Nexus, and malformed JSON gets a plain `400`.

### Limits

| What | Default | Counted for |
|---|---|---|
| Attempts to sign in, to check an invitation or to make an account | 10 a minute, together | Address of the caller |
| New codes, mails, pictures | 10 a minute, each | User |
| Mails with a code | 2 a minute and 6 an hour | Address that gets them |
| Meetings without a call | 20 an hour | User |
| Searches | 60 a minute | User |
| Calls started | 10 a minute | User |
| Messages sent and edited | 60 a minute | User |
| Conversations created | 30 an hour | User |
| Notices of typing | 40 a minute, not adjustable | User |
| Reactions | 60 a minute, not adjustable | User |
| Uploads of files | 30 a minute | User |
| Media credentials | 30 a minute, not adjustable | User |
| Event streams | 10 at the same time | Device |

## Wakes

A device that is not listening can still learn of a call, if the operator has
switched on a provider. The only one so far is `web-push`, for browsers.

- A wake is **empty**. It says only "look now": the device opens the event
  stream or asks `GET /calls/current`, like after any pause. If no call rings,
  `GET /calls?missed=true` tells which call was missed. Show names only from these
  answers. After showing a call that rings, send `POST /calls/{id}/notified`.
- It comes once per call and device while the call rings, and not to a device
  that has reported `ringing`. It comes once more to every registered device when
  the recipient has missed the call, unless they have seen it, within 10 minutes
  of its end. It can come twice after a restart of the server.
- One registration belongs to one device. Signing out removes it. A subscription that the browser still has is
  no consent: register it again only if `registered` is `true` for this device, or after the person's choice.
- It comes for new messages from others too, if the user has `notifiesMessages`: after the device has had no
  event stream for 30 seconds and a message is that old, once per device and conversation until the
  conversation is read on any device or the device connects, at most 10 times an hour per device. Then ask
  `GET /devices/current/news` and show one notification per conversation, replacing an earlier one; a call wake
  asks the same, so show only what changed. While a client holds its event stream it shows new messages itself.
- `GET /devices/current/notifications` lists the providers. Register again
  whenever the client starts: the same registration changes nothing, a new one
  replaces the old one.

For `web-push`, subscribe with `options.applicationServerKey` and send the
`PushSubscription` as JSON:

```http
PUT /api/v1/devices/current/notifications/web-push
{ "registration": { "endpoint": "https://fcm.googleapis.com/fcm/send/…", "keys": { "p256dh": "…", "auth": "…" } } }
```

Nexus keeps only the endpoint, and only of the push services of Chrome, Edge,
Firefox and Safari. If the key in `options` is not the one of the subscription,
subscribe again.

## Apps for phones

**Nexus has no push messages for apps yet.** A phone app can be called only while
it holds its event stream. The system ends it soon after the app has left the
screen. A browser on a phone can use [wakes](#wakes).

```mermaid
stateDiagram-v2
    [*] --> screen
    screen: On the screen. Stream open, can be called
    background: In the background. Stream closed, cannot be called
    meeting: In the meeting
    screen --> background: close the stream
    background --> screen: open the stream, fetch after sync
    screen --> meeting: open the link
    meeting --> screen: the person comes back, or the call is over
```

| Subject | What to do |
|---|---|
| The token | Keep it where the system keeps secrets, readable also while the phone is locked, and **not in backups**: two phones with the same token are one device for Nexus, and signing out one signs out both |
| Several servers | Every organisation has a Nexus of its own. Keep address, token and user ID together, and open one stream for each server |
| Signing in | Scan the QR code inside the app. The camera of the system opens the browser and signs in the browser |
| Missed calls | After coming back, `GET /calls` says what is new in `newMissed` |
| The meeting | Open the link in the browser of the system, or in a web view that may use microphone and camera. In a web view you notice through the stream when the call is over, and can close it. Or [show the conversation in the app](#with-a-client-of-your-own) |
| Apps made of web pages | A web view sends an `Origin` of its own, and Nexus answers changes with `403 foreign-origin`. Send the requests with native code |
| A changing network | Open a new stream with the same stream ID at once, instead of waiting for 12 seconds of silence |

**An app is often newer or older than the server,** because every organisation
updates when it wants: see [Staying compatible and up to date](#staying-compatible-and-up-to-date).

## What may change

**Before Nexus 1.0.0 the API can still change** so that a client has to be changed
too. The [changelog](../CHANGELOG.md) then says so at the top of the release. Plan for it: an app
should be easy to update, and say so in a friendly way if the server does not
understand it. Two things never change: the [discovery document](#discovery-document) in format 1, and `GET /version`.

**From 1.0.0 on** `/api/v1` keeps its meaning. Removing or renaming something, or
giving it another meaning, then needs a new version beside the old one. The old one stays until **both** six months
and two minor releases have passed. Only a security problem may force a faster
change.

These things can be added at any time, before and after 1.0.0, so a client must live with
them:

- fields that it does not know: ignore them
- new types of problems: go by the status
- new states of a call, reasons for a failure or for its end: show them in a neutral way
- new types of calls: treat an unknown one like `audio`
- new events: ignore them

Code that is generated from the description often stops at a value that is not
in a list. Set the generator so that it accepts unknown values and fields.

The [changelog](../CHANGELOG.md) names every change.

## Checklist for a client

- [ ] The token is stored safely, and deleted only after `401` with `sign-in-required`.
- [ ] Nothing secret is in a log: code, token, link, media credentials.
- [ ] One `requestId` for each press of the button, the same when repeating.
- [ ] The stream is opened again after 12 seconds of silence, with the same stream ID.
- [ ] After `sync` the state is fetched, whatever was known before.
- [ ] An incoming call stops ringing when its time is over, also without a connection.
- [ ] `ringing` is sent only when somebody can notice the call.
- [ ] `409` shows what is true now, and no error.
- [ ] `Retry-After` is respected.
- [ ] After `ended` the conversation is left.
- [ ] 5 minutes before the time limit, the call says so.
- [ ] With media credentials: one attempt at a time, and no new one by itself after `DUPLICATE_IDENTITY`.
- [ ] Unknown fields, states, types of calls and events do no harm.
- [ ] `ring.sound` is respected.
- [ ] Before signing out the last device, the person is told.
- [ ] The discovery document is read at the first contact, at every start and after `410 client-too-old`, and its
  rule is applied before signing in.
- [ ] Every request of the API sends `Nexus-Client`.
- [ ] `410 client-too-old` says that the client must be updated, and is not repeated.
- [ ] The `position` of a conversation is kept as given, and `reset` reads the newest page again.
- [ ] Changes are routed by `threadId`; messages up to `visibleAfter` are dropped.
- [ ] A message in the outbox keeps its `requestId` across failures and restarts.
- [ ] An edit sends `expectedContentRevision`; after `edit-conflict` the person's draft stays.
