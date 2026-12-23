import { describe, expect, it } from 'vitest';
import worker from '../../public/push-worker.js?raw';

interface Shown {
  title: string;
  tag: string;
  body?: string;
  silent?: boolean;
  renotify?: boolean;
  close(): void;
}

type Answer = () => Promise<Response> | Response;

const person = (displayName: string) => ({ id: displayName, displayName });
const call = (name: string, state = 'connecting') => ({
  id: name.toLowerCase(),
  role: 'recipient',
  state,
  type: 'video',
  otherUser: person(name),
});
const json = (data: unknown, status = 200) => Response.json(data, { status });
const current = (value: unknown) => () => json({ revision: 1, current: value });
const missedPage =
  (name: string, newMissed = 1) =>
  () =>
    json({ revision: 2, calls: [{ ...call(name, 'missed'), new: true }], newMissed, more: false });
const movedOn = () => json({ revision: 3, current: null, call: call('Alice', 'missed') }, 409);

/** Runs public/push-worker.js with a fake service worker scope. */
function scope({ visible = false } = {}) {
  const live = new Map<string, Shown>();
  const shown: Shown[] = [];
  const posted: string[] = [];
  const badge: number[] = [];
  const timeouts: AbortController[] = [];
  const server: { current: Answer; missed: Answer; report: Answer; news: Answer } = {
    news: () => json({ conversations: [] }),
    current: current(call('Alice')),
    missed: () => json({ revision: 2, calls: [], newMissed: 0, more: false }),
    report: () =>
      json({ revision: 2, current: call('Alice', 'notified'), call: call('Alice', 'notified') }),
  };
  let push: (() => Promise<unknown>) | undefined;
  const self = {
    addEventListener: (
      name: string,
      listener: (event: { waitUntil(work: Promise<unknown>): void }) => void,
    ) => {
      if (name === 'push') {
        push = () => {
          let work: Promise<unknown> = Promise.resolve();
          listener({ waitUntil: (promise) => (work = promise) });
          return work;
        };
      }
    },
    clients: {
      matchAll: async () =>
        visible ? [{ visibilityState: 'visible', url: 'https://nexus.test/' }] : [],
    },
    navigator: { setAppBadge: async (count: number) => void badge.push(count) },
    registration: {
      showNotification: async (title: string, options: Omit<Shown, 'title' | 'close'>) => {
        const item: Shown = {
          title,
          ...options,
          close: () => live.get(options.tag) === item && live.delete(options.tag),
        };
        shown.push(item);
        live.set(options.tag, item);
      },
      getNotifications: async ({ tag }: { tag?: string } = {}) =>
        [...live.values()].filter((item) => !tag || item.tag === tag),
    },
  };
  const fetch = async (path: string, init?: { method?: string; signal?: AbortSignal }) => {
    if (init?.method === 'POST') {
      posted.push(path);
      return server.report();
    }
    const answer =
      path === '/api/v1/calls/current'
        ? server.current
        : path === '/api/v1/devices/current/news'
          ? server.news
          : server.missed;
    return Promise.race([
      answer(),
      new Promise<never>((_, reject) =>
        init?.signal?.addEventListener('abort', () => reject(new Error('timeout'))),
      ),
    ]);
  };
  // Time limits that the test ends itself.
  const signals = {
    timeout: () => {
      const limit = new AbortController();
      timeouts.push(limit);
      return limit.signal;
    },
  };
  new Function('self', 'fetch', 'AbortSignal', worker)(self, fetch, signals);
  return {
    server,
    shown,
    posted,
    badge,
    timeouts,
    titles: () => [...live.values()].map((item) => item.title),
    push: () => push?.() ?? Promise.reject(new Error('No push listener.')),
  };
}

/** A promise that the test fulfils. */
function later() {
  let resolve: (value: Response) => void = () => undefined;
  const promise = new Promise<Response>((done) => (resolve = done));
  return { promise, resolve };
}

const tick = () => new Promise((resolve) => setTimeout(resolve));

describe('push worker', () => {
  it('names the caller of a call that rings and reports that it is shown', async () => {
    const browser = scope();
    await browser.push();
    expect(browser.shown).toMatchObject([
      {
        title: 'Alice is calling',
        body: 'Video call',
        tag: 'nexus-call-alice',
        silent: false,
        renotify: true,
      },
    ]);
    expect(browser.posted).toEqual(['/api/v1/calls/alice/notified']);
  });

  it('shows a call quietly beside a visible page, which may still be connecting', async () => {
    const browser = scope({ visible: true });
    await browser.push();
    expect(browser.shown).toMatchObject([
      { title: 'Alice is calling', silent: true, renotify: false },
    ]);
  });

  it('removes the call when the report says that it has moved on', async () => {
    const browser = scope();
    browser.server.report = movedOn;
    await browser.push();
    expect(browser.titles()).toEqual([]);
  });

  it('replaces the call quietly on a second wake for it, without a second report', async () => {
    const browser = scope();
    await browser.push();
    browser.server.current = current(call('Alice', 'notified'));
    await browser.push();
    expect(browser.shown.at(-1)).toMatchObject({
      title: 'Alice is calling',
      silent: true,
      renotify: false,
    });
    expect(browser.posted).toHaveLength(1);
  });

  it('names the caller of a missed call, closes the call and counts it on the icon', async () => {
    const browser = scope();
    await browser.push();
    browser.server.current = current(null);
    browser.server.missed = missedPage('Alice', 2);
    await browser.push();
    expect(browser.titles()).toEqual(['Missed call from Alice']);
    expect(browser.badge).toEqual([2]);
  });

  it('cannot let a late missed call close a newer call', async () => {
    const browser = scope();
    const late = later();
    browser.server.current = current(null);
    browser.server.missed = () => late.promise;
    const first = browser.push();
    await tick();
    browser.server.current = current(call('Bob'));
    browser.server.report = () =>
      json({ current: call('Bob', 'notified'), call: call('Bob', 'notified') });
    const second = browser.push();
    late.resolve(missedPage('Alice')());
    await Promise.all([first, second]);
    expect(browser.titles()).toEqual(['Missed call from Alice', 'Bob is calling']);
  });

  it('cannot let a late call come back after it was missed', async () => {
    const browser = scope();
    const late = later();
    browser.server.current = () => late.promise;
    const first = browser.push();
    await tick();
    browser.server.report = movedOn;
    browser.server.current = current(null);
    browser.server.missed = missedPage('Alice');
    const second = browser.push();
    late.resolve(current(call('Alice'))());
    await Promise.all([first, second]);
    expect(browser.titles()).toEqual(['Missed call from Alice']);
  });

  it('names who wrote, once per conversation, and closes what was read meanwhile', async () => {
    const browser = scope();
    browser.server.current = current(null);
    browser.server.news = () =>
      json({
        conversations: [
          { id: 'c1', kind: 'direct', sender: 'Ada', count: 1 },
          { id: 'c2', kind: 'group', sender: 'Bo', count: 3 },
        ],
      });
    await browser.push();
    expect(browser.shown).toMatchObject([
      { title: 'New message from Ada', tag: 'nexus-message-c1', body: undefined },
      { title: 'New messages from Bo', tag: 'nexus-message-c2', body: 'In a group' },
    ]);
    expect(JSON.stringify(browser.shown)).not.toContain('text');

    // The same again changes nothing; read elsewhere, it goes.
    browser.server.news = () =>
      json({ conversations: [{ id: 'c2', kind: 'group', sender: 'Bo', count: 3 }] });
    await browser.push();
    expect(browser.shown).toHaveLength(2);
    expect(browser.titles()).toEqual(['New messages from Bo']);
  });

  it('shows calls alone where the server knows nothing of messages', async () => {
    const browser = scope();
    browser.server.current = current(null);
    browser.server.news = () => json({}, 404);
    await browser.push();
    expect(browser.shown).toMatchObject([{ title: 'Nexus', body: 'Nothing new.' }]);
  });

  it('shows a neutral notification when Nexus does not answer, or not in time', async () => {
    const browser = scope();
    browser.server.current = () => json({}, 503);
    await browser.push();
    expect(browser.titles()).toEqual(['Nexus']);

    const slow = scope();
    slow.server.current = () => new Promise<Response>(() => undefined);
    const waiting = slow.push();
    await tick();
    slow.timeouts[0]?.abort();
    await waiting;
    expect(slow.shown).toMatchObject([{ title: 'Nexus', body: 'Open Nexus to see what is new.' }]);
    expect(slow.posted).toEqual([]);
  });
});
