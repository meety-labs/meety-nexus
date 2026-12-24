![Meety Nexus](https://raw.githubusercontent.com/russlank/meety-nexus/v0.5.0/doc/branding/banner/meety-nexus-banner-light.png)

**Call people on your own server.** Meety Nexus adds accounts, ringing and accepting to [Meety](https://github.com/russlank/meety), the self-hosted video meetings: press a name, it rings on the other side, and after accepting, both talk in a Meety meeting.

[Source code](https://github.com/russlank/meety-nexus) · [User guide](https://github.com/russlank/meety-nexus/blob/v0.5.0/doc/user-guide.md) · [Deployment](https://github.com/russlank/meety-nexus/blob/v0.5.0/doc/deployment.md) · [Client API](https://github.com/russlank/meety-nexus/blob/v0.5.0/doc/client-api.md) · [Changelog](https://github.com/russlank/meety-nexus/blob/v0.5.0/CHANGELOG.md)

![People, calls and devices in Meety Nexus](https://raw.githubusercontent.com/russlank/meety-nexus/v0.5.0/doc/images/start.png)

## Features

- Runs in the browser; users install nothing.
- No open registration and no passwords: people sign in with a code from you, or by e-mail if you allow it, or create their own account with an invitation from you.
- All devices of a person ring; one accepts.
- Messages between two people and in groups, with threads, reactions and files. Pictures, video and sound
  play in the browser. Stored on your server, readable by it, as e-mail is.
- Personal directory with pictures, who of your contacts is connected, history with missed calls, ringing tones and notifications.
- If you switch it on, a closed browser or phone shows calls and missed calls.
- A new meeting with one press, and a link for guests without an account. Or one planned for later, with the
  link by mail and a calendar file.
- Nexus Admin for the people who run it, with audit records.
- A documented API for other clients, which can also show the conversation themselves.
- Everything stays on your server, unless you switch on mail, Gravatar or notifications for closed browsers.

## The image

It contains the server (ASP.NET Core 10) and its two web applications. It needs a PostgreSQL 18 and a Meety 0.5 with its integration API: take the same first two numbers. It runs without root and with a read-only file system.

```sh
docker pull russlank/meety-nexus:0.5.0
```

| Tag | Meaning |
| --- | --- |
| `0.5.0` | This exact release (recommended) |
| `0.4`, `0` | The newest release of that minor or major version |
| `latest` | The newest release |

Built for `linux/amd64` and `linux/arm64`. The image for `arm64` has the same application files, but has not been tried on such a machine yet; [reports](https://github.com/russlank/meety-nexus/issues) are welcome. Only releases are published here.

## Getting started

Use the Compose files of the same version. On your own computer, with Meety and everything else:

```sh
git clone --branch v0.5.0 --depth 1 https://github.com/russlank/meety-nexus.git
cd meety-nexus/deploy/compose
./setup.sh local
docker compose up -d --wait
./nexus user create alice && ./nexus code create alice
```

Then open the link that it shows. There are two more presets: `complete` for a server that has nothing yet (with certificates from Let's Encrypt), and `existing-meety` for a server with Meety and a reverse proxy. All steps are in the [deployment guide](https://github.com/russlank/meety-nexus/blob/v0.5.0/doc/deployment.md).

## Ports

| Port | For |
| --- | --- |
| 8090 | Web client and Client API. Put a reverse proxy with HTTPS in front of it |
| 8091 | Nexus Admin. Keep it closed to the outside, or let in only networks that you know |

## License

[MIT](https://github.com/russlank/meety-nexus/blob/v0.5.0/LICENSE)
