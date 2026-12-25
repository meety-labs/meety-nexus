import type {
  Attachment,
  CallData,
  CallState,
  ChatMessage,
  Contact,
  ConversationDetails,
  ConversationSummary,
  HistoryPage,
  OwnAccount,
  PastCall,
} from '../protocol';

/** Conversations, answered at once. */
export interface FakeChats {
  list: ConversationSummary[];
  details: ConversationDetails[];
  messages: Record<string, ChatMessage[]>;
  /** The paths of what was changed, with the method first. */
  changes: string[];
  /** Grows with every message. */
  version: number;
  /** Uploaded files, by ID: sent ones too. */
  uploads?: Record<string, Attachment>;
}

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
  /** If set, `/conversations` answers at once from it; otherwise like any other request. */
  chats: FakeChats | null = null;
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
    if (this.chats && path.startsWith('/conversations')) {
      return Promise.resolve(chatAnswer(this.chats, init?.method ?? 'GET', path, init?.body));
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
  removesPhotoLocation: true,
  notifiesMessages: true,
  features: {
    email: true,
    gravatar: true,
    presence: true,
    meetings: true,
    invitations: false,
    messages: false,
    attachments: null,
  },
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

function chatAnswer(chats: FakeChats, method: string, path: string, body: unknown): Response {
  const json = (value: unknown, status = 200) => new Response(JSON.stringify(value), { status });
  const content = typeof body === 'string' ? (JSON.parse(body) as Record<string, unknown>) : {};
  const [, id, part] = /^\/conversations\/?([^/?]*)\/?([^/?]*)/.exec(path) ?? [];
  const found = chats.details.find((item) => item.id === id);
  if (method !== 'GET') {
    chats.changes.push(`${method} ${path}`);
  }
  if (!id && method === 'GET') {
    return json({ conversations: chats.list, next: null });
  }
  if (!id && method === 'POST') {
    const direct = chats.details.find(
      ({ kind, members }) =>
        kind === 'direct' && members.some(({ user }) => user.id === content.with),
    );
    return direct ? json(direct) : json({ type: 'urn:meety-nexus:user-not-found' }, 404);
  }
  if (!found) {
    return json({ type: 'urn:meety-nexus:conversation-not-found' }, 404);
  }
  const messages = (chats.messages[found.id] ??= []);
  if (!part && method === 'GET') {
    return json(found);
  }
  if (!part && method === 'DELETE') {
    chats.details = chats.details.filter((item) => item !== found);
    chats.list = chats.list.filter((item) => item.id !== found.id);
    chats.messages[found.id] = [];
    return new Response(null, { status: 204 });
  }
  if (part === 'cleared' && method === 'PUT') {
    found.visibleAfter = Math.max(found.visibleAfter, Number(content.upTo));
    chats.messages[found.id] = messages.filter(({ sequence }) => sequence > found.visibleAfter);
    return new Response(null, { status: 204 });
  }
  // Every change counts as one: the version is the number of changes, and one answer has them all.
  const position = `${chats.version}.${found.visibleAfter}`;
  if (part === 'messages' && method === 'GET') {
    const shown = messages.filter(({ threadId }) => threadId === null);
    return json({ messages: shown, complete: true, position });
  }
  const thread = /\/threads\/([^/?]+)\/replies/.exec(path)?.[1];
  if (thread && method === 'GET') {
    const root = messages.find(({ id: message }) => message === thread);
    if (!root) return json({ type: 'urn:meety-nexus:message-not-found' }, 404);
    const replies = messages.filter(({ threadId }) => threadId === thread);
    return json({ root, messages: replies, complete: true, position });
  }
  if (part === 'changes' && method === 'GET') {
    const [version = 0, floor = 0] = (/[?&]after=([^&]+)/.exec(path)?.[1] ?? '')
      .split('.')
      .map(Number);
    const reset = floor !== found.visibleAfter || version > chats.version;
    const changed = reset
      ? []
      : messages
          .filter(({ changedIn }) => changedIn > version)
          .sort((a, b) => a.changedIn - b.changedIn || a.sequence - b.sequence);
    return json({
      messages: changed,
      position,
      hasMore: false,
      reset,
      visibleAfter: found.visibleAfter,
    });
  }
  const edited = /\/messages\/([^/?]+)$/.exec(path)?.[1];
  if (edited && method === 'PATCH') {
    const message = messages.find(({ id: known }) => known === edited);
    if (!message) return json({ type: 'urn:meety-nexus:message-not-found' }, 404);
    if (content.expectedContentRevision !== message.contentRevision) {
      return json({ type: 'urn:meety-nexus:edit-conflict', message }, 409);
    }
    chats.version++;
    message.contentRevision++;
    message.text = String(content.text);
    message.editedAt = '2026-12-21T10:05:00Z';
    message.changedIn = chats.version;
    if (Array.isArray(content.attachments)) {
      const before = message.attachments ?? [];
      message.attachments = (content.attachments as string[]).flatMap((wanted) => {
        const file = before.find(({ id: known }) => known === wanted) ?? chats.uploads?.[wanted];
        return file ? [file] : [];
      });
    }
    return json(message);
  }
  const reacted = /\/messages\/([^/?]+)\/reactions$/.exec(path)?.[1];
  if (reacted && method === 'PUT') {
    const message = messages.find(({ id: known }) => known === reacted);
    if (!message) return json({ type: 'urn:meety-nexus:message-not-found' }, 404);
    const emoji = String(content.emoji);
    const me = found.members[0]?.user.id ?? '';
    const others = message.reactions.filter((reaction) => reaction.emoji !== emoji);
    const known = message.reactions.find((reaction) => reaction.emoji === emoji);
    const users = (known?.users ?? []).filter((user) => user !== me);
    if (content.on === true) users.push(me);
    chats.version++;
    message.reactions =
      users.length === 0
        ? others
        : [...others, { emoji, count: users.length, mine: users.includes(me), users }];
    message.changedIn = chats.version;
    return json(message);
  }
  if (part === 'attachments' && method === 'POST') {
    const uploads = (chats.uploads ??= {});
    const id = `u${Object.keys(uploads).length + 1}`;
    const name = decodeURIComponent(/[?&]name=([^&]+)/.exec(path)?.[1] ?? '');
    if (name.startsWith('refused'))
      return json({ type: 'urn:meety-nexus:attachment-refused' }, 400);
    const size = body instanceof Blob ? body.size : 0;
    uploads[id] = {
      id,
      name,
      contentType: 'text/plain',
      size,
      width: null,
      height: null,
      available: true,
      inline: false,
    };
    return json(uploads[id], 201);
  }
  if (part === 'messages' && method === 'POST') {
    const sequence = messages.length + 1;
    const [own] = found.members;
    const threadId = typeof content.threadId === 'string' ? content.threadId : null;
    chats.version++;
    const sent: ChatMessage = {
      id: String(content.requestId),
      sequence,
      author: own?.user ?? null,
      kind: 'text',
      text: String(content.text),
      createdAt: '2026-12-21T10:00:00Z',
      editedAt: null,
      deletedAt: null,
      changedIn: chats.version,
      contentRevision: 1,
      threadId,
      replies: 0,
      lastReplyAt: null,
      reactions: [],
      attachments: ((content.attachments as string[] | undefined) ?? []).flatMap((upload) => {
        const file = chats.uploads?.[upload];
        return file ? [file] : [];
      }),
    };
    messages.push(sent);
    const root = messages.find(({ id: message }) => message === threadId);
    if (root) {
      Object.assign(root, {
        replies: root.replies + 1,
        lastReplyAt: sent.createdAt,
        changedIn: chats.version,
      });
    }
    return json(sent, 201);
  }
  return new Response(null, { status: 204 });
}
