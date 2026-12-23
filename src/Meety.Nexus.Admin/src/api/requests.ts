import type {
  AuditAnswer,
  CodeAnswer,
  EmptiedAnswer,
  FileStatus,
  InstallationDefaultsInfo,
  InvitationsAnswer,
  JobInfo,
  Leftovers,
  NewInvitationAnswer,
  RestoredFiles,
  RevokedSignIns,
  RemovedAnswer,
  SessionAnswer,
  Status,
  TestMailAnswer,
  UserDevicesAnswer,
  UserInfo,
  UsersAnswer,
} from './generated';

const prefix = 'urn:meety-nexus:';

/** How often a running job is asked about, in milliseconds. */
const jobPoll = 1_000;

const failedJob = (): never => {
  throw new Refused('job-failed', 'It failed. The log of Nexus says why.');
};

/** The server has answered and refused. `message` can be shown as it is. */
export class Refused extends Error {
  readonly kind: string;

  constructor(kind: string, message: string) {
    super(message);
    this.kind = kind;
  }
}

/** Nobody has answered, or the server cannot work at the moment. */
export class Away extends Error {
  /** Nexus has answered itself, and cannot use its database. */
  readonly withoutDatabase: boolean;

  constructor(message: string, withoutDatabase = false, options?: ErrorOptions) {
    super(message, options);
    this.withoutDatabase = withoutDatabase;
  }
}

export interface AuditFilter {
  action?: string;
  user?: string;
  from?: string;
  to?: string;
  before?: number;
}

/** What the requests need to know, and what they learn. */
export interface Surroundings {
  fetch: typeof fetch;
  /** Somebody has used the page since the last request. Only such requests keep the session alive.
   * Asking makes it `false`. */
  somebodyActed: () => boolean;
  /** After every answer of a signed-in administrator. */
  sessionLasts: (milliseconds: number) => void;
}

const query = (values: Record<string, string | number | undefined>) =>
  new URLSearchParams(
    Object.entries(values).flatMap(([name, value]) =>
      value === undefined || value === '' ? [] : [[name, String(value)]],
    ),
  ).toString();

/** The requests of the Admin API. The browser adds the cookie; no script can read it. */
export class Requests {
  readonly #around: Surroundings;

  constructor(around: Surroundings) {
    this.#around = around;
  }

  who = (signal?: AbortSignal) => this.#send<SessionAnswer>('GET', 'session', undefined, signal);
  signIn = (name: string, password: string) =>
    this.#send<SessionAnswer>('POST', 'session', { name, password });
  setUp = (code: string, password: string) =>
    this.#send<SessionAnswer>('POST', 'setup', { code, password });
  signOut = () => this.#send<undefined>('DELETE', 'session');
  confirm = (password: string) =>
    this.#send<undefined>('POST', 'session/confirmation', { password });
  changePassword = (password: string) => this.#send<undefined>('PUT', 'me/password', { password });

  status = (signal: AbortSignal) => this.#send<Status>('GET', 'status', undefined, signal);
  testMail = (address: string) => this.#send<TestMailAnswer>('POST', 'mail/test', { address });
  audit = (filter: AuditFilter, signal?: AbortSignal) =>
    this.#send<AuditAnswer>('GET', `audit?${query({ ...filter })}`, undefined, signal);

  users = (search: string, after?: string, signal?: AbortSignal) =>
    this.#send<UsersAnswer>('GET', `users?${query({ search, after })}`, undefined, signal);
  user = (id: string, signal?: AbortSignal) =>
    this.#send<UserInfo>('GET', `users/${id}`, undefined, signal);
  createUser = (loginName: string, displayName: string, email: string) =>
    this.#send<UserInfo>('POST', 'users', {
      loginName,
      displayName: displayName || null,
      email: email || null,
    });
  changeUser = (
    id: string,
    change: { loginName?: string; displayName?: string; disabled?: boolean; email?: string },
  ) => this.#send<UserInfo>('PATCH', `users/${id}`, change);
  removePicture = (id: string) => this.#send<undefined>('DELETE', `users/${id}/picture`);
  deleteUser = (id: string) => this.#send<undefined>('DELETE', `users/${id}`);
  createCode = (id: string) => this.#send<CodeAnswer>('POST', `users/${id}/code`);
  withdrawCode = (id: string) => this.#send<undefined>('DELETE', `users/${id}/code`);
  devices = (id: string, signal?: AbortSignal) =>
    this.#send<UserDevicesAnswer>('GET', `users/${id}/devices`, undefined, signal);
  removeDevice = (id: string, device: string) =>
    this.#send<undefined>('DELETE', `users/${id}/devices/${device}`);
  removeAllDevices = (id: string) => this.#send<RemovedAnswer>('DELETE', `users/${id}/devices`);

  invitations = (signal?: AbortSignal) =>
    this.#send<InvitationsAnswer>('GET', 'invitations', undefined, signal);
  createInvitation = (wanted: { expiresAt?: string; email?: string; note?: string }) =>
    this.#send<NewInvitationAnswer>('POST', 'invitations', {
      expiresAt: wanted.expiresAt || null,
      email: wanted.email || null,
      note: wanted.note || null,
    });
  withdrawInvitation = (id: string) => this.#send<undefined>('DELETE', `invitations/${id}`);

  settings = (signal?: AbortSignal) =>
    this.#send<InstallationDefaultsInfo>('GET', 'settings', undefined, signal);
  changeSettings = (wanted: InstallationDefaultsInfo) =>
    this.#send<InstallationDefaultsInfo>('PUT', 'settings', wanted);

  revokeAll = () => this.#send<RevokedSignIns>('POST', 'recovery/revoke-all');
  leftovers = (signal?: AbortSignal) =>
    this.#send<Leftovers>('GET', 'recovery/cleanup', undefined, signal);
  cleanUp = () => this.#send<Leftovers>('POST', 'recovery/cleanup');

  files = (signal?: AbortSignal) => this.#send<FileStatus>('GET', 'files', undefined, signal);
  /** Runs as a job on the server: waits for its end, and tells how many files were checked meanwhile. */
  verifyFiles = async (lostOnly: boolean, progress?: (processed: number) => void) =>
    (await this.#follow(await this.#send<JobInfo>('POST', 'files/verify', { lostOnly }), progress))
      .verify ?? failedJob();
  /** Runs as a job on the server, like a check. */
  sweepFiles = async (dryRun: boolean, force = false, progress?: (processed: number) => void) =>
    (
      await this.#follow(
        await this.#send<JobInfo>('POST', 'files/sweep', { dryRun, force }),
        progress,
      )
    ).sweep ?? failedJob();
  restoreFiles = () => this.#send<RestoredFiles>('POST', 'files/quarantine/restore');
  emptyQuarantine = () => this.#send<EmptiedAnswer>('POST', 'files/quarantine/empty');

  async #follow(job: JobInfo, progress?: (processed: number) => void): Promise<JobInfo> {
    while (job.state === 'running') {
      await new Promise((resolve) => setTimeout(resolve, jobPoll));
      job = await this.#send<JobInfo>('GET', `jobs/${encodeURIComponent(job.id)}`);
      progress?.(job.processed);
    }
    return job;
  }

  async #send<T>(method: string, path: string, content?: unknown, signal?: AbortSignal) {
    const headers: Record<string, string> = {};
    if (content !== undefined) {
      headers['Content-Type'] = 'application/json';
    }
    if (this.#around.somebodyActed()) {
      headers['Nexus-By-Person'] = '1';
    }

    let response: Response;
    let text: string;
    try {
      response = await this.#around.fetch(`/admin/v1/${path}`, {
        method,
        headers,
        body: content === undefined ? undefined : JSON.stringify(content),
        cache: 'no-store',
        credentials: 'same-origin',
        redirect: 'error',
        signal,
      });
      text = await response.text();
    } catch (error) {
      signal?.throwIfAborted();
      throw new Away(
        method === 'GET'
          ? 'Nexus does not answer.'
          : 'Nexus did not answer. Check whether it was done before you try again.',
        false,
        { cause: error },
      );
    }

    const ends = Date.parse(response.headers.get('Nexus-Session-Ends') ?? '');
    const now = Date.parse(response.headers.get('Date') ?? '');
    if (!Number.isNaN(ends)) {
      // The clock of this computer may be wrong, so only the difference counts.
      this.#around.sessionLasts(ends - (Number.isNaN(now) ? Date.now() : now));
    }
    if (response.ok) {
      return (text ? JSON.parse(text) : undefined) as T;
    }

    const { type, title } = problem(text);
    if (type?.startsWith(prefix) && title && response.status !== 503) {
      throw new Refused(type.slice(prefix.length), title);
    }
    throw new Away(
      title ?? `Nexus does not answer (${response.status}).`,
      response.status === 503 && type !== undefined,
    );
  }
}

function problem(text: string): { type?: string; title?: string } {
  try {
    const { type, title } = JSON.parse(text) as Record<string, unknown>;
    return {
      type: typeof type === 'string' ? type : undefined,
      title: typeof title === 'string' ? title : undefined,
    };
  } catch {
    return {}; // Something between this page and Nexus has answered.
  }
}
