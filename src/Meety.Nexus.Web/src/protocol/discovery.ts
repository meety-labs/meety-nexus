import { isObject } from './contract';

/** The contract of the Client API this client was written for, `major.minor`. The server names the same value
 * (`ClientContract.Current`); a test compares them. */
export const contract = '0.5';

/** Below the server's address. Outside every generation of the API: it stays where it is. */
export const discoveryPath = '/.well-known/meety-nexus';

/** One file of a release. `url` is an https address or a path below the server's address. */
export interface Download {
  platform: string;
  kind: string;
  url: string;
  sha256?: string;
}

/** What a server says about one kind of client. */
export interface ClientRelease {
  /** Older versions do not work with this server. */
  minimum?: string;
  /** Older versions work, and may be told gently that there is a newer one. */
  recommended?: string;
  releases?: string;
  downloads: Download[];
}

/** Format 1 of the discovery document. Fields that this client does not know are ignored. */
export interface Discovery {
  format: number;
  product: 'meety-nexus';
  server: { version: string; commit?: string };
  installation?: { name: string };
  apis: { client: { base: string; contract: string; oldest: string } };
  clients: { web: { url: string } } & Partial<Record<ClientKind, ClientRelease>>;
  links: Record<string, string>;
}

export type ClientKind = 'desktop' | 'android' | 'ios';

const isText = (value: unknown): value is string => typeof value === 'string';

const isDownload = (value: unknown): value is Download =>
  isObject(value) &&
  isText(value.platform) &&
  isText(value.kind) &&
  isText(value.url) &&
  (value.sha256 === undefined || isText(value.sha256));

const isRelease = (value: unknown): value is ClientRelease =>
  isObject(value) &&
  (value.minimum === undefined || isText(value.minimum)) &&
  (value.recommended === undefined || isText(value.recommended)) &&
  (value.releases === undefined || isText(value.releases)) &&
  Array.isArray(value.downloads) &&
  value.downloads.every(isDownload);

/** Format 1, or a later format that kept it: only what this client reads is checked. */
export const isDiscovery = (value: unknown): value is Discovery => {
  if (!isObject(value) || value.product !== 'meety-nexus' || typeof value.format !== 'number')
    return false;
  const { server, apis, clients, links } = value;
  const api = isObject(apis) ? apis.client : undefined;
  return (
    isObject(server) &&
    isText(server.version) &&
    isObject(api) &&
    isText(api.base) &&
    isText(api.contract) &&
    isText(api.oldest) &&
    isObject(clients) &&
    isObject(clients.web) &&
    isText(clients.web.url) &&
    (['desktop', 'android', 'ios'] as const).every(
      (kind) => clients[kind] === undefined || isRelease(clients[kind]),
    ) &&
    isObject(links)
  );
};

/** What a client does with a server:
 * - `update`: it does not work; say so, offer `release`, and do not sign in.
 * - `notice`: it works; a newer version is recommended.
 * - `fits`: it works.
 * `serverOlder`: the server speaks an older contract; what it does not answer stays hidden. */
export interface Fit {
  verdict: 'fits' | 'notice' | 'update';
  serverOlder: boolean;
  release?: ClientRelease;
}

/** The rule of the discovery document for a client of `kind` in `version`, written for `built`. */
export function fit(
  discovery: Discovery,
  kind: ClientKind,
  version: string,
  built: string = contract,
): Fit {
  const release = discovery.clients[kind];
  const api = discovery.apis.client;
  const serverOlder = compareVersions(built, api.contract) > 0;
  const below = (limit: string | undefined) =>
    limit !== undefined && compareVersions(version, limit) < 0;
  const verdict =
    compareVersions(built, api.oldest) < 0 || below(release?.minimum)
      ? 'update'
      : below(release?.recommended)
        ? 'notice'
        : 'fits';
  return release ? { verdict, serverOlder, release } : { verdict, serverOlder };
}

/** Compares `major.minor[.patch][-suffix]`: numbers first, and a version with a suffix comes before the same
 * one without. What is no version counts as the oldest. */
export function compareVersions(left: string, right: string): number {
  const parse = (text: string) => {
    const match = /^(\d+)\.(\d+)(?:\.(\d+))?(-[^+]*)?(?:\+.*)?$/.exec(text);
    return match
      ? {
          numbers: [Number(match[1]), Number(match[2]), Number(match[3] ?? 0)],
          pre: match[4] !== undefined,
        }
      : { numbers: [-1, -1, -1], pre: false };
  };
  const a = parse(left);
  const b = parse(right);
  for (let index = 0; index < 3; index++) {
    const difference = (a.numbers[index] ?? 0) - (b.numbers[index] ?? 0);
    if (difference !== 0) return Math.sign(difference);
  }
  return a.pre === b.pre ? 0 : a.pre ? -1 : 1;
}

/** The value of the `Nexus-Client` header, such as `desktop/0.2.0 contract=0.5`. */
export const clientHeader = (client: string) => `${client} contract=${contract}`;
