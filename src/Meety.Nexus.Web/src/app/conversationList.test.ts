import type { Api, ConversationPage, ConversationSummary } from '../protocol';
import { ConversationList, type ListState } from './conversationList';

const summary = (number: number, unread = 0): ConversationSummary => ({
  id: `c${number}`,
  kind: 'group',
  name: `Group ${number}`,
  others: [],
  members: 3,
  role: 'member',
  last: null,
  unread,
  readUpTo: 0,
  version: 1,
  activeAt: '2026-12-21T10:00:00Z',
});

/** The server: pages of 50, the newest first; the cursor is the position after the page. */
function fakeServer(count: number) {
  const server = {
    conversations: Array.from({ length: count }, (_, index) => summary(index + 1)),
    reads: 0,
    /** Holds the answers back until the test resolves it. */
    gate: null as Promise<void> | null,
  };
  const api = {
    conversations: async (after: string | null): Promise<ConversationPage> => {
      server.reads++;
      const from = after === null ? 0 : Number(after);
      if (server.gate) await server.gate;
      const conversations = server.conversations.slice(from, from + 50);
      const next = from + 50 < server.conversations.length ? String(from + 50) : null;
      return { conversations, next };
    },
  } as unknown as Api;
  return { server, api };
}

function start(count: number) {
  const { server, api } = fakeServer(count);
  let state: ListState | null = null;
  const list = new ConversationList(
    api,
    () => 0.5,
    (next) => (state = next),
  );
  const ids = () => state?.list?.map(({ id }) => id);
  return { server, list, ids, state: () => state };
}

const settle = () => new Promise<void>((resolve) => setTimeout(resolve, 0));

test('a conversation removed beyond the first page is gone after the next change', async () => {
  const { server, list, ids, state } = start(52);
  await list.refresh();
  await list.more();
  expect(ids()).toHaveLength(52);

  server.conversations.splice(50, 1); // c51 at the source.
  await list.refresh();
  expect(ids()).toHaveLength(51);
  expect(ids()).not.toContain('c51');
  expect(state()?.more).toBe(false);
  await list.more(); // Nothing more: the cursor is the new one.
  expect(ids()).toHaveLength(51);
});

test('a conversation that moves across a page boundary is there once, where the server has it', async () => {
  const { server, list, ids } = start(52);
  await list.refresh();
  await list.more();

  const moved = server.conversations.splice(51, 1);
  server.conversations.unshift(...moved);
  server.conversations[1] = { ...summary(1), name: 'Renamed', unread: 4 };
  await list.refresh();
  expect(ids()?.slice(0, 2)).toEqual(['c52', 'c1']);
  expect(new Set(ids()).size).toBe(52);
});

test('only the first page is read while only that one was loaded', async () => {
  const { server, list, ids, state } = start(52);
  await list.refresh();
  server.reads = 0;
  await list.refresh();
  expect(server.reads).toBe(1);
  expect(ids()).toHaveLength(50);
  expect(state()?.more).toBe(true);
});

test('changes during a read make one more read, not one each', async () => {
  const { server, list, state } = start(3);
  await list.refresh();
  server.reads = 0;
  let open: () => void = () => undefined;
  server.gate = new Promise<void>((resolve) => (open = resolve));
  const asked = [list.refresh(), list.refresh(), list.refresh(), list.refresh()];
  server.conversations[0] = summary(1, 7);
  server.gate = null;
  open();
  await Promise.all(asked);
  expect(server.reads).toBe(2);
  expect(state()?.unread).toBe(7);
});

test('a later part asked for before the list was read again is dropped', async () => {
  const { server, list, ids } = start(52);
  await list.refresh();
  let open: () => void = () => undefined;
  server.gate = new Promise<void>((resolve) => (open = resolve));
  const more = list.more();
  server.conversations.splice(0, 52, summary(99));
  const again = list.refresh();
  server.gate = null;
  open();
  await Promise.all([more, again]);
  await settle();
  expect(ids()).toEqual(['c99']);
});
