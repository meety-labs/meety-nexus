import type { CallData, CallState, Contact, HistoryPage, OwnAccount, PastCall } from '../protocol';

/** A server in memory: each opened stream and each request waits until the test answers it. */
export class FakeServer {
  /** `end`: the server closes the stream, as when it restarts. */
  streams: { send: (text: string) => void; end: () => void; aborted: boolean }[] = [];
  requests: {
    path: string;
    content: unknown;
    signal: AbortSignal | null | undefined;
    answer: (status: number, body: unknown) => void;
    fail: () => void;
  }[] = [];
  refuseStreams: (() => Response) | null = null;
  attempts: number[] = [];
  streamIds = new Set<string>();
  /** Answered at once, because the history is fetched beside everything else. `null`: not now. A
   * function answers each request by its path. */
  history: Answer | ((path: string) => Answer) = page(1, []);
  histories: string[] = [];
  contacts: Contact[] = [];
  /** Answered at once, too. `null`: a server before 0.5. */
  account: OwnAccount | null = ownAccount();
  online: string[] = [];
  byEmail = false;
  /** Answered at once: the open invitation behind any code, or none. */
  invitation: { expiresAt: string; email: string | null } | null = null;
  settings = { version: 0, settings: {} as Record<string, string> };
  /** If set, `/version` answers at once with it; otherwise like any other request. */
  build: { version: string; commit: string } | null = null;

  readonly fetch: typeof fetch = (input, init) => {
    const path = String(input).replace('/api/v1', '');
    if (path.startsWith('/events?')) {
      this.streamIds.add(path);
      this.attempts.push(performance.now());
      if (this.refuseStreams) {
        return Promise.resolve(this.refuseStreams());
      }
      const stream: FakeServer['streams'][number] = {
        send: () => undefined,
        end: () => undefined,
        aborted: false,
      };
      const body = new ReadableStream<Uint8Array>({
        start: (controller) => {
          stream.send = (text) => controller.enqueue(new TextEncoder().encode(text));
          stream.end = () => controller.close();
        },
      });
      init?.signal?.addEventListener('abort', () => (stream.aborted = true));
      this.streams.push(stream);
      return Promise.resolve(new Response(body));
    }
    if (init?.method === 'GET' && /^\/calls(\?|$)/.test(path)) {
      this.histories.push(path);
      const history = typeof this.history === 'function' ? this.history(path) : this.history;
      const status = history ? 200 : 503;
      return Promise.resolve(history ?? {}).then(
        (answer) => new Response(JSON.stringify(answer), { status }),
      );
    }
    if (init?.method === 'GET' && path === '/directory') {
      return Promise.resolve(new Response(JSON.stringify({ users: this.contacts })));
    }
    if (init?.method === 'GET' && path === '/account') {
      return Promise.resolve(answered(this.account));
    }
    if (init?.method === 'GET' && path === '/presence') {
      return Promise.resolve(answered(this.account && { users: this.online }));
    }
    if (init?.method === 'GET' && path === '/sign-in') {
      return Promise.resolve(answered(this.account && { byEmail: this.byEmail }));
    }
    if (init?.method === 'POST' && path === '/invitations/check') {
      return Promise.resolve(
        this.invitation
          ? new Response(JSON.stringify(this.invitation))
          : new Response(JSON.stringify({ type: 'urn:meety-nexus:code-not-valid' }), {
              status: 400,
            }),
      );
    }
    if (path === '/version' && this.build) {
      return Promise.resolve(new Response(JSON.stringify(this.build)));
    }
    if (init?.method === 'GET' && path === '/settings') {
      return Promise.resolve(new Response(JSON.stringify(this.settings)));
    }
    return new Promise((resolve, reject) => {
      init?.signal?.addEventListener('abort', () =>
        reject(new DOMException('aborted', 'AbortError')),
      );
      this.requests.push({
        path,
        content: typeof init?.body === 'string' ? JSON.parse(init.body) : undefined,
        signal: init?.signal,
        // Every answer with a revision also has the version of the settings.
        answer: (status, body) =>
          resolve(
            new Response(
              body === null
                ? null
                : JSON.stringify({ settingsVersion: this.settings.version, ...(body as object) }),
              { status },
            ),
          ),
        fail: () => reject(new TypeError('network')),
      });
    });
  };

  async event(name: string, data: unknown = {}) {
    this.streams.at(-1)?.send(`event: ${name}\ndata: ${JSON.stringify(data)}\n\n`);
    await settle();
  }

  async answer(body: unknown, status = 200) {
    const request = this.requests.shift();
    if (!request) {
      throw new Error('Nobody has asked.');
    }
    request.answer(status, body);
    await settle();
    return request.path;
  }
}

const answered = (body: object | null) =>
  new Response(JSON.stringify(body ?? {}), { status: body ? 200 : 404 });

export const ownAccount = (rest: Partial<OwnAccount> = {}): OwnAccount => ({
  user: { id: 'u', loginName: 'alice', displayName: 'Alice', picture: null },
  email: null,
  emailToConfirm: null,
  showsPresence: true,
  features: { email: true, gravatar: true, presence: true, meetings: true, invitations: false },
  ...rest,
});

type Answer = HistoryPage | Promise<HistoryPage> | null;

export const page = (
  revision: number,
  calls: PastCall[],
  rest: Partial<HistoryPage> = {},
): HistoryPage => ({ revision, calls, more: false, newMissed: 0, ...rest });

export const past = (id: string, isNew = false, rest: Partial<PastCall> = {}): PastCall => ({
  id,
  type: 'audio',
  role: 'recipient',
  state: 'missed',
  missed: true,
  new: isNew,
  startedAt: '2026-12-10T08:30:00Z',
  otherUser: { id: 'u', displayName: 'Bob', picture: null },
  canCall: true,
  failure: null,
  endReason: null,
  ...rest,
});

export const settle = () => vi.advanceTimersByTimeAsync(0);

export const call = (
  id: string,
  state: CallState,
  version: number,
  secondsLeft: number | null = 20,
): CallData => ({
  id,
  state,
  version,
  secondsLeft,
  type: 'audio',
  role: 'recipient',
  otherUser: { id: 'u', displayName: 'Bob', picture: null },
  onThisDevice: false,
  failure: null,
  endReason: null,
});
