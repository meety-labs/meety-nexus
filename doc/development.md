# Development

For people who change Nexus itself. To write a client, you need only the
[Client API](client-api.md) and a [local installation](deployment.md#on-this-computer).

- [What you need](#what-you-need) and [start everything](#start-everything)
- [Start only the server](#start-only-the-server)
- [Tests and gates](#tests-and-gates)
- [Change an API](#change-an-api), [the tables](#change-the-tables), [dependencies](#dependencies)
- [The container image](#the-container-image) and [publishing](#publishing)

```mermaid
flowchart LR
    subgraph P["Normal processes: debug them"]
        W["Web client :5183"] --> S["Server :8090, :8091"]
        A["Nexus Admin :5184"] --> S
    end
    subgraph C[Containers]
        D[("PostgreSQL :5442")]
        M["Meety :8180"] --> L["LiveKit :7980"]
    end
    S --> D
    S --> M
    H["Aspire dashboard :17400"] -. "logs, traces" .- S
```

## What you need

- Linux, or WSL 2 on Windows; nothing else is checked
- .NET SDK 10
- Node.js 24 or newer
- Docker

## Start everything

```bash
(cd src/Meety.Nexus.Web && npm ci)      # once
(cd src/Meety.Nexus.Admin && npm ci)    # once
dotnet run --project src/Meety.Nexus.AppHost
```

This starts PostgreSQL, Meety and LiveKit in containers, and the Nexus server
and the two web applications as normal processes that you can debug. In Visual Studio or
Rider, start the project `Meety.Nexus.AppHost`. Ctrl+C stops everything.

| Address | What |
|---|---|
| `http://127.0.0.1:5183` | Nexus |
| `http://127.0.0.1:5184` | Nexus Admin |
| `http://127.0.0.1:8090/version` | Nexus server |
| `http://127.0.0.1:8180` | Meety |
| Printed at the start, port 17400 | Dashboard with states, logs and traces |

Meety's own development stacks use other ports, so both can run at the same
time. PostgreSQL is on port 5442 and LiveKit on 7980 to 7982.

Passwords and keys are generated at the first start and stored outside the
repository. The database stays between starts. To begin with an empty one, stop
the stack and run `docker volume rm meety-nexus-dev-database`.

LiveKit needs the address of this machine in the local network. If it is not
found, or the wrong one is used, set it:

```bash
dotnet user-secrets --project src/Meety.Nexus.AppHost set LiveKit:MediaAddress 192.168.1.20
```

### Create users

There is no public registration. While the stack runs, create a user and a
one-time code:

```bash
dotnet run --no-build --project src/Meety.Nexus.Server -- user create alice --name "Alice"
dotnet run --no-build --project src/Meety.Nexus.Server -- code create alice
```

Open `http://127.0.0.1:5183` and sign in with the code. To call somebody, sign
in as a second user in another browser or a private window.

A program signs in like this and gets a token for its further requests:

```bash
curl -X POST http://127.0.0.1:8090/api/v1/devices -H "Content-Type: application/json" \
  -d '{"code":"<code>","deviceName":"Terminal"}'
curl http://127.0.0.1:8090/api/v1/me -H "Authorization: Bearer <token>"
```

### Create an administrator

```bash
dotnet run --no-build --project src/Meety.Nexus.Server -- admin create root
```

Open the link that it shows and set a password. From then on you can do the
rest in Nexus Admin.

Use Chrome, Edge or Firefox for local development. Safari keeps the sign-in
only with HTTPS.

### Use another Meety image

The stack uses a released version of Meety. For another one, set the image, the
tag or both, as a user secret like above or for one start:

```bash
Meety__Image=meety Meety__Tag=local dotnet run --project src/Meety.Nexus.AppHost
```

This works with an image that you built yourself or with a tag that an
integration branch of Meety publishes. Docker does not look for a newer image
under a tag that it already has: run `docker pull` first.

### Use a Meety that runs already

For working on both at the same time. Start Meety's own development stack with
its integration API, store the key of that API once and start the other
profile:

```bash
dotnet user-secrets --project src/Meety.Nexus.AppHost set Meety:ApiKey <key>
dotnet run --project src/Meety.Nexus.AppHost --launch-profile nexus-running-meety
```

The profile expects Meety's server at `http://127.0.0.1:8080` and its pages at
`http://127.0.0.1:5173`. Other addresses go into `Meety:ApiUrl` and
`Meety:PublicUrl`.

## Start only the server

With any PostgreSQL 18. Store the settings once, outside the repository. Meety
is only needed when a call is accepted:

```bash
cd src/Meety.Nexus.Server
dotnet user-secrets set "Nexus:Database:ConnectionString" \
  "Host=127.0.0.1;Port=5432;Database=nexus;Username=nexus;Password=<password>"
dotnet user-secrets set "Nexus:PublicBaseUrl" "http://127.0.0.1:5183"
dotnet user-secrets set "Nexus:Meety:PublicUrl" "<address of a Meety>"
dotnet user-secrets set "Nexus:Meety:ApiKey" "<key of its integration API>"
dotnet run
```

`http://127.0.0.1:8090/health/ready` answers `Healthy` as soon as the server
has created its tables. `npm run dev` in `src/Meety.Nexus.Web` starts the web
client at `http://127.0.0.1:5183`; it passes requests on to the server. For
Nexus Admin, set `Nexus:Admin:PublicBaseUrl` to `http://127.0.0.1:5184` and run
`npm run dev` in `src/Meety.Nexus.Admin`.

All settings: [Configuration](configuration.md#settings-of-the-server). All
commands: [Operations](operations.md#commands); during development write
`dotnet run --no-build --project src/Meety.Nexus.Server --` instead of
`./nexus`. The development stack sends logs, traces and metrics to its
dashboard.

## Tests and gates

```bash
ci/gates.sh          # everything
ci/gates.sh dotnet   # server
ci/gates.sh web      # web applications
```

| Project | Checks |
|---|---|
| `Meety.Nexus.UnitTests` | Rules without a database, and which folder may use which |
| `Meety.Nexus.IntegrationTests` | The real server with a real PostgreSQL, also with broken connections and after a crash of either; a stand-in for Meety, and the released Meety for what Nexus expects of it |
| `Meety.Nexus.E2E` | A browser signs in; two people call each other, meet, and hear and see each other with simulated devices; one loses the network and gets it back; the [example client](api/example-client.py) talks with a browser and with another program; three tabs ring once, also in Firefox and WebKit; two contacts see each other connected, with a picture, and one creates a meeting; an administrator lets somebody in and out again. Needs the development stack |

The integration tests start PostgreSQL, Meety and LiveKit with Docker. To use
an existing PostgreSQL instead, put its connection string into
`NEXUS_IT_POSTGRES`. **Use one that serves nothing else:** the tests kill its
processes to see what happens after a crash, and leave their databases behind.
The account must be a superuser. `NEXUS_IT_MEETY` does the same for Meety. It needs the settings in `.woodpecker/ci.yaml`, and no meeting
may be running. To try a version of Meety before its release, name its image in
`NEXUS_IT_MEETY_IMAGE`.

Outside WSL, the suite can run out of network ports on Windows. All integration tests run in parallel, each with a server and a database of its own; the gate
runs at most 16 at a time. Tests that
need the whole machine say so (`DisableParallelization`). After 10 minutes the gate stops; the test that
hangs is the one that is missing in the output.

`NEXUS_IT_SKIP` switches groups of tests off, as a comma-separated list; they are reported as skipped,
with the reason:

| Group | Tests |
|---|---|
| `crash` | PostgreSQL is killed during work (`DatabaseRestartTests`) |
| `load` | many clients at once (`LoadTests`) |

```sh
NEXUS_IT_SKIP=crash ci/gates.sh dotnet
```

The Woodpecker pipeline skips `crash` for now: on its disk, PostgreSQL sometimes needs longer to
recover than the tests wait. Locally, everything runs.

The versions of the three images are in `.woodpecker/ci.yaml`, in the test
project and in the AppHost. A gate checks that they agree.

```bash
ci/apphost-check.sh
```

starts the development stack, checks it, runs the browser test and stops it
again. Run it after changing the stack or an image version. It needs a browser:
run `npx playwright install chromium` in `src/Meety.Nexus.E2E` once, or set
`NEXUS_CHECK_BROWSER=container` to use the one in Playwright's image.

## Change an API

Other programs rely on the Client API. A test fails if a request or a problem
type is missing in [client-api.md](client-api.md) or [admin-api.md](admin-api.md).
After a change, write the descriptions and the types
of the web applications again, and look at the difference:

```bash
NEXUS_UPDATE_DESCRIPTIONS=1 dotnet test --project src/Meety.Nexus.IntegrationTests
(cd src/Meety.Nexus.Web && npm run api-types)
(cd src/Meety.Nexus.Admin && npm run api-types)
```

Adding a field or a problem type is fine. Removing or renaming one, or giving
it another meaning, needs a new version of the API.

## Change what devices know

Devices keep what they have read and then ask only for the changes. So for
every change to members, messages, reactions or files, also from an
administrator or a background job, say:

- which views become stale,
- how the other devices learn of it (a new version, an event, or both),
- what a repeated request returns.

`FollowedConversation` in the integration tests follows a conversation as the
clients do and compares it with a fresh read. Use it in the tests of such a
change.

## Change the tables

```bash
dotnet tool restore
cd src/Meety.Nexus.Server
dotnet ef migrations add <Name> -o Storage/Migrations
```

Never change a migration that has been released.

## Dependencies

Versions are in `src/Directory.Packages.props`, separately for the application
and the tests. Lock files are part of the repository. After changing a version,
run `dotnet restore src/Meety.Nexus.slnx --force-evaluate`.

### Meety Nexus UI

The web client takes `@meety-labs/ui` as the tarball of a
[GitHub release](https://github.com/russlank/meety-nexus-ui/releases). Each
release carries a `.sha256` file. To take another version:

```sh
cd src/Meety.Nexus.Web
v=0.1.1
url="https://github.com/russlank/meety-nexus-ui/releases/download/v$v/meety-labs-ui-$v.tgz"
curl -fsSLO "$url" && curl -fsSLO "$url.sha256" && sha256sum -c "meety-labs-ui-$v.tgz.sha256"
rm -f meety-labs-ui-$v.tgz*
rm -rf node_modules/@meety-labs && npm uninstall @meety-labs/ui
npm install --save-exact "$url"
```

The lock file keeps the hash of the tarball, so `npm ci` refuses a changed one.
Installing needs access to `github.com`. Run `ci/gates.sh web` and the browser
tests after every change of the library.

### The client as a package

Other programs, such as a desktop client, use the communication client of
Nexus instead of a copy of it. `npm run pack:client` in `src/Meety.Nexus.Web`
writes `package-out/meety-labs-nexus-client-<version>.tgz`
(`@meety-labs/nexus-client`, the version of Nexus) and its SHA-256 beside it.
The same commit gives the same tarball. Each release on GitHub carries both
files; programs install the tarball by its release URL.

| Entry | Contents | May import |
|---|---|---|
| `@meety-labs/nexus-client/core` | `Client`, `Api`, `ApiError`, the types and rules of the Client API | nothing outside itself: no React, no `window` or `document` |
| `@meety-labs/nexus-client/browser` | `BrowserSound`, `BrowserNotifications` | nothing outside itself |
| `@meety-labs/nexus-client/views` | `App`, the theme; style sheet `views.css` | React, `@meety-labs/ui` (peer dependencies), `lucide-react`, `uqr` |

A program that shows the client gives it its own `Platform` and an `Api`. It
can add its own settings to the Settings page (`<App extraSettings={…}>`) and
decide what a click on a notification does
(`new BrowserNotifications({ onClick })`).
`ci/gates.sh web` builds the package and fails if an entry imports more than
the table allows. Change the code here, not in the program that uses it.

## The container image

```bash
docker build -t meety-nexus:local .
cd deploy/compose && ./setup.sh local
NEXUS_IMAGE=meety-nexus NEXUS_VERSION=local docker compose up -d --wait
```

```bash
ci/image-check.sh            # needs Docker, takes some minutes
ci/image-check.sh pictures   # takes the pictures in doc/images again
```

The first builds the image and follows the documentation: a new installation, calls in three browsers, backup and
restore, the steps after an incident, a database on another server, and the [example
client](api/example-client.py). Run it after changing the Dockerfile or
`deploy/compose`, and before a release.

`ci/compose-check.sh` and `ci/kubernetes-check.sh` check the files in `deploy` without starting
anything. Without `kubectl` and `kubeconform`:

```bash
docker run --rm -v "$PWD:/repo:ro" -w /repo alpine/k8s:1.35.0 sh ci/kubernetes-check.sh
```

`ci/scan-image.sh IMAGE` looks for known security holes in a finished image and fails if a high or critical one
could be closed by a newer version. Run it by hand before a release (see below) and after a notice about the base
image of .NET; no pipeline runs it.

The versions of PostgreSQL, Meety, LiveKit, .NET and Node.js are in several
files; `ci/gates.sh` checks that they agree.

## Publishing

Every push, pull request and tag runs the gates. After a push to one of these
branches, and for a tag, the image is then built once and published. For a pull request it is
only built.

| Event | Image tags | Where |
|---|---|---|
| Push to `main` | `dev` | Registry of the project |
| Push to `feature/NAME`, `fix/NAME`, `integration/NAME` | `feature-NAME`, … | Registry of the project |
| Tag `v1.2.3` | `1.2.3`, `1.2`, `1`, `latest`, for `amd64` and `arm64` | Also Docker Hub, with the release on GitHub |
| Tag `v1.2.3-rc.1` | `1.2.3-rc.1` | Registry of the project |

There are no tags for single commits or builds; `/version` names the commit.

To make a release: set the version in `src/Directory.Build.props`, in the
presets of `deploy/compose`, in `deploy/kubernetes` (`newTag` in the example and the image in `base`), in `README.md` and in `deploy/dockerhub/README.md`, give the
*Unreleased* part of the changelog its number and date, run
`ci/check-version.sh v1.2.3`, `ci/image-check.sh` and `ci/scan-image.sh` on the image of the branch, merge, and
push the tag.
Pipeline and the names of its secrets: `.woodpecker/publish.yaml`.
