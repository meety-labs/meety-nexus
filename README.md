<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="doc/branding/banner/meety-nexus-banner-dark.svg">
    <img alt="Meety Nexus" src="doc/branding/banner/meety-nexus-banner-light.svg" width="100%">
  </picture>
</p>

# Meety Nexus

[![Docker Hub](https://img.shields.io/docker/v/russlank/meety-nexus?sort=semver&style=flat-square&logo=docker&label=Docker%20Hub&color=0d9488)](https://hub.docker.com/r/russlank/meety-nexus/tags)
[![GitHub Release](https://img.shields.io/github/v/release/russlank/meety-nexus?sort=semver&style=flat-square&logo=github&label=GitHub%20release&color=0d9488)](https://github.com/russlank/meety-nexus/releases/latest)
[![Docker Pulls](https://img.shields.io/docker/pulls/russlank/meety-nexus?style=flat-square&logo=docker&label=Pulls&color=2496ED)](https://hub.docker.com/r/russlank/meety-nexus)
[![License](https://img.shields.io/github/license/russlank/meety-nexus?style=flat-square&color=0d9488)](LICENSE)
[![GitHub Stars](https://img.shields.io/github/stars/russlank/meety-nexus?style=flat-square&logo=github&color=0d9488)](https://github.com/russlank/meety-nexus/stargazers)
[![GitHub Sponsors](https://img.shields.io/badge/Sponsor-%E2%9D%A4-db61a2?style=flat-square&logo=githubsponsors&logoColor=white)](https://github.com/sponsors/russlank)
[![Buy Me A Coffee](https://img.shields.io/badge/Buy%20Me%20A%20Coffee-%23FFDD00.svg?style=flat-square&logo=buy-me-a-coffee&logoColor=black)](https://buymeacoffee.com/russlank)

**Call people on your own server.** Meety Nexus adds accounts, ringing and
accepting to [Meety](https://github.com/russlank/meety), the self-hosted video
meetings: press a name, it rings on the other side, and after accepting, both
talk in a Meety meeting.

<p>
  <img src="doc/images/start.png" height="420" alt="Contacts with pictures, who is connected, and the details of one person">
  &nbsp;
  <img src="doc/images/incoming-phone.png" height="420" alt="An incoming video call on a phone">
</p>

- Runs in the browser, with nothing to install for users.
- No open registration and no passwords: people sign in with a code from you, or by e-mail if you allow it, or create their own account with an invitation from you.
- All devices of a person ring; one accepts.
- Messages between two people and in groups, with threads, reactions and files. Pictures, video and sound
  play in the browser. Stored on your server, readable by it, as e-mail is.
- Personal directory with pictures, who of your contacts is connected, history with missed calls, ringing tones, notifications.
- If you switch it on, a closed browser or phone shows calls and missed calls.
- A new meeting with one press, and a link for guests without an account. Or one planned for later, with the
  link by mail and a calendar file.
- [Nexus Admin](doc/admin-guide.md) for the people who run it, with audit records.
- [A documented API](doc/client-api.md) for other clients.
- Everything stays on your server. Nothing is sent to others, unless you switch on mail, Gravatar or notifications for closed browsers.

**State:** before 1.0, and meant for small groups. The [changelog](CHANGELOG.md) names what is new in each release.

## How it works

```mermaid
sequenceDiagram
    participant A as Alice
    participant N as Nexus
    participant B as Bob
    participant M as Meety
    A->>N: Call Bob
    N->>B: It rings
    B->>N: Accept
    N->>M: A meeting, please
    M-->>N: Link
    N-->>A: Link
    N-->>B: Link
    A->>M: Sound and picture
    B->>M: Sound and picture
```

Nexus arranges the call; the conversation takes place in Meety. Meety stays
usable without Nexus.

## Try it

You need Docker. This starts Nexus, PostgreSQL, Meety and LiveKit on your
computer:

```bash
git clone --branch v0.5.1 --depth 1 https://github.com/russlank/meety-nexus.git
cd meety-nexus/deploy/compose
./setup.sh local
docker compose up -d --wait
./nexus user create alice && ./nexus code create alice
./nexus user create bob && ./nexus code create bob
```

Open the two links in two different browsers, and call. For a server:
[Deployment](doc/deployment.md), with Docker Compose or [on Kubernetes](deploy/kubernetes/README.md).

## Documentation

| For | Read |
|---|---|
| Users | [User guide](doc/user-guide.md) |
| Administrators | [Guide to Nexus Admin](doc/admin-guide.md) |
| Operators | [Deployment](doc/deployment.md), [configuration](doc/configuration.md), [operations](doc/operations.md), [security and privacy](doc/security.md) |
| Developers of clients | [Client API](doc/client-api.md), [Admin API](doc/admin-api.md) |
| Developers of Nexus | [Development](doc/development.md), [architecture](doc/architecture.md), [contributing](CONTRIBUTING.md) |

[All documents](doc/README.md) · [Changelog](CHANGELOG.md) · [Report a vulnerability](SECURITY.md)

## Parts

| Folder | Content |
|---|---|
| [src/Meety.Nexus.Server](src/Meety.Nexus.Server) | Server: ASP.NET Core 10 with PostgreSQL 18 |
| [src/Meety.Nexus.Web](src/Meety.Nexus.Web) | Client in the browser: React and Vite |
| [src/Meety.Nexus.Admin](src/Meety.Nexus.Admin) | Nexus Admin: React and Vite |
| [deploy/compose](deploy/compose) | Installation with Docker Compose |
| [deploy/kubernetes](deploy/kubernetes) | Example for Kubernetes |
| [ci](ci) | Quality gates and checks, the same locally and in CI |

## License

[MIT](LICENSE). Both web applications contain the typeface Manrope under the SIL
Open Font License 1.1; they hand out its text at `/licenses/manrope-OFL.txt`.
The web client's icons are from [Lucide](https://lucide.dev) under the ISC
license, at `/licenses/lucide-ISC.txt`.
Its components come from [Meety Nexus UI](https://github.com/russlank/meety-nexus-ui)
under the MIT license.
