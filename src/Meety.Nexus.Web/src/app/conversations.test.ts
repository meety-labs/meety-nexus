import {
  ApiError,
  EditConflict,
  type Api,
  type ChatMessage,
  type ConversationDetails,
  type ConversationSummary,
  type MessageChanges,
  type MessagePage,
} from '../protocol';
import { fakePlatform } from '../test/platform';
import { Conversations, type ConversationsState } from './conversations';

const bob = { id: 'b', loginName: 'bob', displayName: 'Bob', picture: null };
const alice = { id: 'a', loginName: 'alice', displayName: 'Alice', picture: null };

const message = (sequence: number, rest: Partial<ChatMessage> = {}): ChatMessage => ({
  id: `m${sequence}`,
  sequence,
  author: bob,
  kind: 'text',
  text: `text ${sequence}`,
  createdAt: '2026-12-21T10:00:00Z',
  editedAt: null,
  deletedAt: null,
  changedIn: sequence,
  contentRevision: 1,
  threadId: null,
  replies: 0,
  lastReplyAt: null,
  reactions: [],
  ...rest,
});

const range = (from: number, to: number) =>
  Array.from({ length: to - from + 1 }, (_, index) => message(from + index));

const summary = (id: string, unread: number): ConversationSummary => ({
  id,
  kind: 'direct',
  name: null,
  others: [bob],
  members: 2,
  role: 'member',
  last: message(1),
  unread,
  readUpTo: 0,
  version: 1,
  activeAt: '2026-12-21T10:00:00Z',
});

const details = (readUpTo = 0): ConversationDetails => ({
  id: 'c',
  kind: 'direct',
  name: null,
  history: 'all',
  role: 'member',
  members: [
    { user: alice, role: 'member', joinedAt: '2026-12-21T09:00:00Z' },
    { user: bob, role: 'member', joinedAt: '2026-12-21T09:00:00Z' },
  ],
  visibleAfter: 0,
  readUpTo,
  lastSequence: 0,
  version: 0,
  createdAt: '2026-12-21T09:00:00Z',
});

const settle = () => vi.advanceTimersByTimeAsync(0);

/** The requests of the client, answered as the test wants. */
function fakeApi() {
  const calls = {
    lists: 0,
    pages: [] as { before?: number; after?: string; thread?: string | null; limit?: number }[],
    sent: [] as { requestId: string; text: string }[],
    read: [] as number[],
    cleared: [] as number[],
    deleted: [] as string[],
    edits: [] as { messageId: string; revision: number; text: string }[],
  };
  const answers = {
    list: [summary('c', 2), summary('d', 3)],
    /** A promise holds the answer back until the test resolves it. */
    pages: [] as (MessagePage | ApiError | Promise<MessagePage>)[],
    sends: [] as (ApiError | null)[],
    details: details() as ConversationDetails | ApiError,
    /** Holds the answer to marking as read until it resolves. */
    readGate: null as Promise<void> | null,
    /** The refusal of the next edit. */
    edit: null as ApiError | null,
  };
  const next = () => {
    const answer = answers.pages.shift() ?? { messages: [], position: '0.0', complete: true };
    return answer instanceof ApiError ? Promise.reject(answer) : Promise.resolve(answer);
  };
  const api = {
    conversations: () => {
      calls.lists++;
      return Promise.resolve({ conversations: answers.list, next: null });
    },
    conversation: () =>
      answers.details instanceof ApiError
        ? Promise.reject(answers.details)
        : Promise.resolve(answers.details),
    messages: (_id: string, query: { before?: number; limit?: number } = {}) => {
      calls.pages.push({ thread: null, ...query });
      return next();
    },
    replies: (_id: string, root: string, query: { before?: number; limit?: number } = {}) => {
      calls.pages.push({ thread: root, ...query });
      return next();
    },
    /** Changes come from the same answers; one that is not `complete` is a reset. */
    changes: async (_id: string, after: string, limit?: number): Promise<MessageChanges> => {
      calls.pages.push(limit === undefined ? { after } : { after, limit });
      const page = await next();
      return {
        messages: page.messages,
        position: page.position,
        hasMore: false,
        reset: !page.complete,
        visibleAfter: 0,
      };
    },
    sendMessage: (_id: string, requestId: string, text: string) => {
      calls.sent.push({ requestId, text });
      const failure = answers.sends.shift();
      return failure
        ? Promise.reject(failure)
        : Promise.resolve(message(10 + calls.sent.length, { id: requestId, author: alice, text }));
    },
    clearConversation: (_id: string, upTo: number) => {
      calls.cleared.push(upTo);
      return Promise.resolve();
    },
    editMessage: (_id: string, messageId: string, revision: number, text: string) => {
      calls.edits.push({ messageId, revision, text });
      const refusal = answers.edit;
      answers.edit = null;
      return refusal
        ? Promise.reject(refusal)
        : Promise.resolve(message(1, { text, contentRevision: revision + 1 }));
    },
    deleteConversation: (id: string) => {
      calls.deleted.push(id);
      return Promise.resolve();
    },
    markRead: (_id: string, upTo: number) => {
      calls.read.push(upTo);
      return answers.readGate ?? Promise.resolve();
    },
  } as unknown as Api;
  return { api, calls, answers };
}

function start(visible = { now: true, listeners: new Set<() => void>() }) {
  const { api, calls, answers } = fakeApi();
  let state: ConversationsState | null = null;
  const platform = fakePlatform({
    isVisible: () => visible.now,
    onVisible: (listener) => {
      visible.listeners.add(listener);
      return () => visible.listeners.delete(listener);
    },
  });
  const conversations = new Conversations(
    api,
    platform,
    () => 0.5,
    (next) => (state = next),
  );
  return { conversations, calls, answers, state: () => state, visible };
}

beforeEach(() => {
  vi.useFakeTimers();
});

afterEach(() => {
  vi.useRealTimers();
});

test('the list comes with the connection and again with every news, with all unread messages', async () => {
  const { conversations, calls, answers, state } = start();
  const stop = conversations.watch();
  await settle();
  expect(calls.lists).toBe(0); // Without a connection nothing can be known.
  conversations.follow(1);
  await settle();
  expect(state()?.list?.map(({ id }) => id)).toEqual(['c', 'd']);
  expect(state()?.unread).toBe(5);
  answers.list = [summary('d', 0)];
  conversations.follow(2);
  await settle();
  expect(state()?.unread).toBe(0);
  stop();
  conversations.follow(3);
  await settle();
  expect(calls.lists).toBe(2); // Nobody looks.
});

test('a change in another conversation reads the list again, not the open one', async () => {
  const { conversations, calls } = start();
  conversations.watch();
  conversations.follow(1);
  conversations.open('c');
  await settle();
  const read = () => ({ lists: calls.lists, pages: calls.pages.length });
  expect(read()).toEqual({ lists: 1, pages: 1 });

  conversations.follow(2, ['d']);
  await settle();
  expect(read()).toEqual({ lists: 2, pages: 1 });
  conversations.follow(3, ['d', 'c']);
  await settle();
  expect(read()).toEqual({ lists: 3, pages: 2 });
  conversations.follow(4); // Named none: all may have changed.
  await settle();
  expect(read()).toEqual({ lists: 4, pages: 3 });
  conversations.follow(4, ['c']); // The same news once more.
  await settle();
  expect(read()).toEqual({ lists: 4, pages: 3 });
});

test('a burst of changes reads the open conversation twice, not once per change', async () => {
  const { conversations, calls, answers } = start();
  conversations.follow(1);
  conversations.open('c');
  await settle();
  let open: (page: MessagePage) => void = () => undefined;
  answers.pages.push(new Promise<MessagePage>((resolve) => (open = resolve)));
  conversations.follow(2, ['c']);
  await settle();
  for (let news = 3; news < 10; news++) conversations.follow(news, ['c']);
  await settle();
  open({ messages: [], position: '0.0', complete: true });
  await settle();
  expect(calls.pages).toHaveLength(3);
});

test('an older page that arrives after a clear brings nothing back', async () => {
  const { conversations, answers, state } = start();
  const shown = () => state()?.open?.messages.map(({ sequence }) => sequence);
  conversations.follow(1);
  answers.pages.push({ messages: range(51, 100), position: '100.0', complete: false });
  conversations.open('c');
  await settle();

  let arrive: (page: MessagePage) => void = () => undefined;
  answers.pages.push(new Promise<MessagePage>((resolve) => (arrive = resolve)));
  const older = conversations.older();
  await settle();

  answers.details = { ...details(), visibleAfter: 100 };
  answers.pages.push({ messages: [], position: '101.0', complete: true });
  await conversations.clear();
  await settle();
  expect(shown()).toEqual([]);

  arrive({ messages: range(1, 50), position: '100.0', complete: true });
  await older;
  await settle();
  expect(shown()).toEqual([]);
});

test('an edit to an older message leaves no gap in the history', async () => {
  const { conversations, calls, answers, state } = start();
  const shown = () => state()?.open?.messages.map(({ sequence }) => sequence);
  conversations.follow(1);
  answers.pages.push({ messages: range(51, 100), position: '100.0', complete: false });
  conversations.open('c');
  await settle();

  answers.pages.push({
    messages: [message(10, { text: 'better', changedIn: 101 })],
    position: '101.0',
    complete: true,
  });
  conversations.follow(2);
  await settle();
  expect(shown()?.[0]).toBe(51);

  answers.pages.push({ messages: range(1, 50), position: '101.0', complete: true });
  await conversations.older();
  expect(calls.pages.at(-1)).toEqual({ before: 51, thread: null });
  expect(shown()).toEqual(range(1, 100).map(({ sequence }) => sequence));
  expect(state()?.open?.messages[9]?.text).toBe('better');
});

test('a long thread shows its root once and first, whatever page of replies is loaded', async () => {
  const { conversations, answers, state } = start();
  const shown = () => state()?.open?.thread?.messages.map(({ sequence }) => sequence);
  conversations.follow(1);
  answers.pages.push({ messages: [message(1)], position: '1.0', complete: true });
  conversations.open('c');
  await settle();

  const root = message(1, { replies: 101, changedIn: 103 });
  const reply = (sequence: number) => message(sequence, { threadId: root.id });
  const replies = (from: number, to: number) =>
    range(from, to).map(({ sequence }) => reply(sequence));
  answers.pages.push({ messages: replies(53, 102), position: '103.0', complete: false, root });
  conversations.openThread(root.id);
  await settle();
  expect(shown()?.slice(0, 2)).toEqual([1, 53]);
  expect(state()?.open?.thread?.messages[0]?.replies).toBe(101);

  answers.pages.push({ messages: replies(3, 52), position: '103.0', complete: false, root });
  await conversations.older(true);
  answers.pages.push({ messages: [reply(2)], position: '103.0', complete: true, root });
  await conversations.older(true);
  expect(shown()).toEqual([1, ...range(2, 102).map(({ sequence }) => sequence)]);

  const edited = { ...root, text: 'better', changedIn: 104 };
  answers.pages.push({ messages: [edited], position: '104.0', complete: true, root: edited });
  conversations.follow(2);
  await settle();
  expect(shown()?.filter((sequence) => sequence === 1)).toHaveLength(1);
  expect(state()?.open?.thread?.messages[0]?.text).toBe('better');
});

test('changes go to the conversation or to the open thread, as they belong', async () => {
  const { conversations, answers, state } = start();
  conversations.follow(1);
  answers.pages.push({ messages: [message(1)], position: '1.0', complete: true });
  conversations.open('c');
  await settle();
  answers.pages.push({ messages: [], position: '1.0', complete: true, root: message(1) });
  conversations.openThread('m1');
  await settle();

  const counted = message(1, { replies: 1, changedIn: 2 });
  const reply = message(2, { threadId: 'm1', changedIn: 2 });
  for (let both = 0; both < 2; both++) {
    answers.pages.push({ messages: [counted, reply], position: '2.0', complete: true });
  }
  conversations.follow(2);
  await settle();
  expect(state()?.open?.messages.map(({ sequence, replies }) => [sequence, replies])).toEqual([
    [1, 1],
  ]);
  expect(state()?.open?.thread?.messages.map(({ sequence }) => sequence)).toEqual([1, 2]);
  expect(state()?.open?.thread?.messages[0]?.replies).toBe(1);
});

test('an edit of a message changed meanwhile shows it as it is now, and fails', async () => {
  const { conversations, calls, answers, state } = start();
  conversations.follow(1);
  answers.pages.push({ messages: [message(1)], position: '1.0', complete: true });
  conversations.open('c');
  await settle();

  const theirs = message(1, { text: 'changed', changedIn: 2, contentRevision: 2 });
  answers.edit = new EditConflict(409, theirs);
  await expect(conversations.edit('m1', 1, 'mine')).rejects.toBeInstanceOf(EditConflict);
  expect(state()?.open?.messages[0]?.text).toBe('changed');

  await conversations.edit('m1', 2, 'mine');
  expect(calls.edits).toEqual([
    { messageId: 'm1', revision: 1, text: 'mine' },
    { messageId: 'm1', revision: 2, text: 'mine' },
  ]);
});

test('an open conversation catches up with what has changed, also with old messages', async () => {
  const { conversations, calls, answers, state } = start();
  conversations.follow(1);
  answers.pages.push({ messages: [message(5), message(6)], position: '6.0', complete: false });
  conversations.open('c');
  await settle();
  expect(state()?.open?.messages.map(({ sequence }) => sequence)).toEqual([5, 6]);
  expect(state()?.open?.older).toBe(true);

  // An old message edited, one deleted, and a new one.
  answers.pages.push({
    messages: [
      message(5, { text: 'better', editedAt: '2026-12-21T10:05:00Z', changedIn: 7 }),
      message(6, { text: null, deletedAt: '2026-12-21T10:06:00Z', changedIn: 8 }),
      message(9, { changedIn: 9 }),
    ],
    position: '9.0',
    complete: true,
  });
  conversations.follow(2);
  await settle();
  expect(calls.pages.at(-1)).toEqual({ after: '6.0' });
  const shown = state()?.open?.messages;
  expect(shown?.map(({ text }) => text)).toEqual(['better', null, 'text 9']);
  expect(state()?.open?.older).toBe(true);

  // Too many changes: the newest page again.
  answers.pages.push({ messages: [], position: '400.0', complete: false });
  answers.pages.push({ messages: [message(300)], position: '400.0', complete: false });
  conversations.follow(3);
  await settle();
  expect(calls.pages.slice(-2)).toEqual([{ after: '9.0' }, { thread: null }]);
  expect(state()?.open?.messages.map(({ sequence }) => sequence)).toEqual([300]);
  expect(state()?.open?.older).toBe(true);
});

test('an answer too large for the desktop app is not asked for again unchanged', async () => {
  const { conversations, calls, answers, state } = start();
  const tooLarge = () => new ApiError(502, 'urn:meety-nexus:answer-too-large');
  conversations.follow(1);
  answers.pages.push(tooLarge(), {
    messages: [message(41), message(50)],
    position: '50.0',
    complete: false,
  });
  conversations.open('c');
  await settle();
  expect(calls.pages).toEqual([{ thread: null }, { thread: null, limit: 10 }]);
  expect(state()?.open?.messages.map(({ sequence }) => sequence)).toEqual([41, 50]);

  // Changes too large come again a few at a time.
  answers.pages.push(tooLarge(), { messages: [message(51)], position: '51.0', complete: true });
  conversations.follow(2);
  await settle();
  expect(calls.pages.slice(-2)).toEqual([{ after: '50.0' }, { after: '50.0', limit: 10 }]);
  expect(state()?.open?.messages.map(({ sequence }) => sequence)).toEqual([41, 50, 51]);

  // Even a few too large: the newest page again.
  answers.pages.push(tooLarge(), tooLarge(), {
    messages: [message(60)],
    position: '60.0',
    complete: false,
  });
  conversations.follow(3);
  await settle();
  expect(calls.pages.slice(-3)).toEqual([
    { after: '51.0' },
    { after: '51.0', limit: 10 },
    { thread: null },
  ]);
  expect(state()?.open?.messages.map(({ sequence }) => sequence)).toEqual([60]);

  // Even a small page too large: no more attempts until something changes.
  answers.pages.push(tooLarge(), tooLarge(), tooLarge(), tooLarge());
  conversations.follow(4);
  await vi.advanceTimersByTimeAsync(60_000);
  expect(calls.pages.slice(-4)).toEqual([
    { after: '60.0' },
    { after: '60.0', limit: 10 },
    { thread: null },
    { thread: null, limit: 10 },
  ]);
});

test('messages go out in order, again with the same ID after a failure, and wait after a refusal', async () => {
  const { conversations, calls, answers, state } = start();
  conversations.follow(1);
  conversations.open('c');
  await settle();
  answers.sends.push(new ApiError(0, 'unreachable'));
  conversations.send('one');
  conversations.send('two');
  await settle();
  expect(state()?.open?.outbox.map(({ text }) => text)).toEqual(['one', 'two']);
  await vi.advanceTimersByTimeAsync(10_000);
  const [first, again, second] = calls.sent;
  expect(again?.requestId).toBe(first?.requestId);
  expect(second?.text).toBe('two');
  expect(state()?.open?.outbox).toEqual([]);
  expect(state()?.open?.messages.map(({ text }) => text)).toEqual(['one', 'two']);

  answers.sends.push(new ApiError(400, 'urn:meety-nexus:invalid-message'));
  conversations.send('three');
  conversations.send('four');
  await settle();
  expect(state()?.open?.outbox.map(({ refused }) => refused)).toEqual([
    'urn:meety-nexus:invalid-message',
    null,
  ]);
  expect(calls.sent).toHaveLength(4); // "four" waits behind it.
  const [refused] = state()?.open?.outbox ?? [];
  conversations.discard(refused?.requestId ?? '');
  await settle();
  expect(calls.sent.at(-1)?.text).toBe('four');
  expect(state()?.open?.outbox).toEqual([]);
});

test('messages on their way go on while another conversation is open, each once, and wait there on return', async () => {
  const { conversations, calls, answers, state } = start();
  const outbox = () => state()?.open?.outbox.map(({ text }) => text);
  conversations.follow(1);
  conversations.open('c');
  await settle();
  answers.sends.push(new ApiError(0, 'unreachable')); // The answer is lost.
  conversations.send('one');
  conversations.send('two');
  await settle();
  conversations.open('d');
  await settle();
  expect(outbox()).toEqual([]); // Not in another conversation.
  conversations.open('c');
  await settle();
  expect(outbox()).toEqual(['one', 'two']);

  await vi.advanceTimersByTimeAsync(10_000);
  expect(new Set(calls.sent.map(({ requestId }) => requestId)).size).toBe(2);
  expect(calls.sent.map(({ text }) => text)).toEqual(['one', 'one', 'two']);
  expect(outbox()).toEqual([]);
  expect(state()?.open?.messages.map(({ text }) => text)).toEqual(['one', 'two']);

  // Refused while elsewhere: it waits on return, to be sent again or discarded.
  answers.sends.push(new ApiError(400, 'urn:meety-nexus:invalid-message'));
  conversations.send('three');
  conversations.open('d');
  await settle();
  conversations.open('c');
  await settle();
  const [refused] = state()?.open?.outbox ?? [];
  expect(refused?.refused).toBe('urn:meety-nexus:invalid-message');
  conversations.discard(refused?.requestId ?? '');
  expect(outbox()).toEqual([]);
});

test('signing out gives up what is not sent', async () => {
  const { conversations, calls, answers, state } = start();
  conversations.follow(1);
  conversations.open('c');
  await settle();
  answers.sends.push(new ApiError(0, 'unreachable'));
  conversations.send('one');
  await settle();
  conversations.forget();
  await vi.advanceTimersByTimeAsync(10_000);
  expect(calls.sent).toHaveLength(1);
  conversations.follow(2);
  conversations.open('c');
  await settle();
  expect(state()?.open?.outbox).toEqual([]);
});

test('what was on a visible screen counts as read, once', async () => {
  const visible = { now: false, listeners: new Set<() => void>() };
  const { conversations, calls, answers, state } = start(visible);
  conversations.follow(1);
  answers.pages.push({ messages: [message(1), message(2)], position: '2.0', complete: true });
  conversations.open('c');
  await settle();
  expect(calls.read).toEqual([]);
  visible.now = true;
  visible.listeners.forEach((listener) => listener());
  await settle();
  expect(calls.read).toEqual([2]);
  expect(state()?.open?.details?.readUpTo).toBe(2);
  answers.details = details(2);
  conversations.follow(2);
  await settle();
  expect(calls.read).toEqual([2]);
});

test('an open window behind other programs is not seen: nothing counts as read until it has the focus', async () => {
  const { api, calls, answers } = fakeApi();
  const seen = { now: false, listeners: new Set<() => void>() };
  const platform = fakePlatform({
    isVisible: () => true, // Visible to the engine, but behind other windows.
    isSeen: () => seen.now,
    onSeen: (listener) => {
      seen.listeners.add(listener);
      return () => seen.listeners.delete(listener);
    },
  });
  const conversations = new Conversations(
    api,
    platform,
    () => 0.5,
    () => undefined,
  );
  conversations.follow(1);
  answers.pages.push({ messages: [message(1), message(2)], position: '2.0', complete: true });
  conversations.open('c');
  await settle();
  expect(calls.read).toEqual([]); // Other devices still hear of it, the phone by push.
  seen.now = true;
  seen.listeners.forEach((listener) => listener());
  await settle();
  expect(calls.read).toEqual([2]);
});

test('a late answer to marking as read keeps the details that came meanwhile', async () => {
  const { conversations, answers, state } = start();
  let answer: () => void = () => undefined;
  answers.readGate = new Promise<void>((resolve) => (answer = resolve));
  conversations.follow(1);
  answers.pages.push({ messages: [message(1)], position: '1.0', complete: true });
  conversations.open('c');
  await settle(); // Marking as read at version 1 waits for its answer.

  answers.details = { ...details(0), name: 'Renamed', version: 2 };
  conversations.follow(2);
  await settle();
  expect(state()?.open?.details?.name).toBe('Renamed');
  answers.readGate = null;
  answer();
  await settle();
  expect(state()?.open?.details).toMatchObject({ name: 'Renamed', version: 2, readUpTo: 1 });
});

test('what comes while it is marking as read is marked right afterwards', async () => {
  const { conversations, calls, answers } = start();
  let answer: () => void = () => undefined;
  answers.readGate = new Promise<void>((resolve) => (answer = resolve));
  conversations.follow(1);
  answers.pages.push({ messages: [message(1)], position: '1.0', complete: true });
  conversations.open('c');
  await settle();
  expect(calls.read).toEqual([1]);

  answers.details = details(0);
  answers.pages.push({ messages: [message(2)], position: '2.0', complete: true });
  conversations.follow(2);
  await settle();
  expect(calls.read).toEqual([1]); // Still waiting for the answer.
  answers.readGate = null;
  answer();
  await settle();
  expect(calls.read).toEqual([1, 2]);
});

test('a conversation without the user is gone, and closing forgets it', async () => {
  const { conversations, answers, state } = start();
  conversations.follow(1);
  answers.details = new ApiError(404, 'urn:meety-nexus:conversation-not-found');
  const close = conversations.open('c');
  await settle();
  expect(state()?.open).toMatchObject({ id: 'c', gone: true, loaded: true });
  close();
  expect(state()?.open).toBeNull();
});

test('clearing goes up to what is on the screen, and then the screen starts anew', async () => {
  const { conversations, calls, answers, state } = start();
  conversations.follow(1);
  answers.pages.push({ messages: [message(1), message(2)], position: '2.0', complete: true });
  conversations.open('c');
  await settle();

  answers.details = { ...details(2), visibleAfter: 2 };
  answers.pages.push({ messages: [], position: '3.0', complete: true });
  await conversations.clear();
  await settle();
  expect(calls.cleared).toEqual([2]);
  expect(calls.pages.at(-1)).toEqual({ thread: null }); // The newest page, not the changes since.
  expect(state()?.open?.messages).toEqual([]);
});

test('cleared on another device: the old messages go here, too', async () => {
  const { conversations, calls, answers, state } = start();
  conversations.follow(1);
  answers.pages.push({ messages: [message(1)], position: '1.0', complete: true });
  conversations.open('c');
  await settle();

  answers.details = { ...details(1), visibleAfter: 1 };
  answers.pages.push({ messages: [message(2)], position: '2.0', complete: true });
  conversations.follow(2);
  await settle();
  expect(calls.pages.at(-1)).toEqual({ thread: null });
  expect(state()?.open?.messages.map(({ sequence }) => sequence)).toEqual([2]);
});

test('deleting asks the server and looks again', async () => {
  const { conversations, calls } = start();
  const stop = conversations.watch();
  conversations.follow(1);
  await settle();
  const lists = calls.lists;
  await conversations.deleteConversation('c');
  await settle();
  expect(calls.deleted).toEqual(['c']);
  expect(calls.lists).toBe(lists + 1);
  stop();
});
