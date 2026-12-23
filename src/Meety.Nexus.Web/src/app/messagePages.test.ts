import type { ChatMessage, MessagePage } from '../protocol';
import { MessagePages } from './messagePages';

const message = (sequence: number, rest: Partial<ChatMessage> = {}): ChatMessage => ({
  id: `m${sequence}`,
  sequence,
  author: null,
  kind: 'text',
  text: `text ${sequence}`,
  createdAt: '2026-12-23T10:00:00Z',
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

const page = (messages: ChatMessage[], version: number, complete = true): MessagePage => ({
  messages,
  position: `${version}.0`,
  complete,
});

const sequences = (pages: MessagePages) => pages.rows.map(({ sequence }) => sequence);

describe('MessagePages', () => {
  it('keeps the history whole when an older message is edited while a later page is shown', () => {
    const pages = new MessagePages();
    expect(pages.newest(page(range(51, 100), 100, false), pages.generation)).toBe(true);

    const edited = message(10, { text: 'corrected', changedIn: 101 });
    pages.changes(page([edited], 101), pages.generation);
    expect(sequences(pages)).toEqual(range(51, 100).map(({ sequence }) => sequence));
    expect(pages.oldest).toBe(51); // The edit does not move the history back.

    expect(pages.olderPage(page(range(1, 50), 101), pages.generation, 51)).toBe(true);
    expect(sequences(pages)).toEqual(range(1, 100).map(({ sequence }) => sequence));
    expect(pages.rows[9]?.text).toBe('corrected'); // The edit waited for its page.
    expect(pages.older).toBe(false);
  });

  it('drops answers to requests from before a reset, also late ones', () => {
    const pages = new MessagePages();
    pages.newest(page(range(51, 100), 100, false), pages.generation);
    const before = pages.generation;

    pages.reset(100); // Cleared up to 100.
    expect(pages.rows).toEqual([]);
    expect(pages.position).toBeNull();
    expect(pages.olderPage(page(range(1, 50), 100), before, 51)).toBe(false);
    expect(pages.changes(page([message(99, { changedIn: 102 })], 102), before)).toBe(false);
    expect(pages.rows).toEqual([]);

    expect(pages.newest(page([], 102), pages.generation)).toBe(true);
    pages.add(message(99)); // A message answered late: cleared away as well.
    pages.add(message(101));
    expect(sequences(pages)).toEqual([101]);
  });

  it('takes an older page only if it continues the history', () => {
    const pages = new MessagePages();
    pages.newest(page(range(51, 100), 100, false), pages.generation);
    expect(pages.olderPage(page(range(1, 9), 100), pages.generation, 10)).toBe(false);
    expect(sequences(pages)[0]).toBe(51);
  });

  it('keeps a thread with gaps whole, with its root', () => {
    const pages = new MessagePages();
    const root = message(3);
    const reply = (sequence: number) => message(sequence, { threadId: root.id });
    pages.newest(page([reply(60), reply(72), reply(90)], 90, false), pages.generation);

    const edited = { ...reply(45), text: 'corrected', changedIn: 95 };
    pages.changes(page([edited, reply(96)], 96), pages.generation);
    expect(sequences(pages)).toEqual([60, 72, 90, 96]);

    pages.olderPage(page([root, reply(40), reply(45)], 96), pages.generation, 60);
    expect(sequences(pages)).toEqual([3, 40, 45, 60, 72, 90, 96]);
    expect(pages.rows[2]?.text).toBe('corrected');
  });

  it('updates only shown messages for changes of the user', () => {
    const pages = new MessagePages();
    pages.newest(page(range(51, 60), 60, false), pages.generation);
    pages.update(message(10, { text: 'not shown', changedIn: 61 }));
    pages.update(message(55, { text: 'shown', changedIn: 61 }));
    expect(sequences(pages)[0]).toBe(51);
    expect(pages.rows.find(({ sequence }) => sequence === 55)?.text).toBe('shown');
  });
});
