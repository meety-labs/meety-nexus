import { Api, WakeApi, type PastCall } from '../protocol';
import { call, FakeServer, ownAccount, page, past, settle } from '../test/fakeServer';
import { FakeBrowser, FakeNotifications, fakePlatform, FakeSound } from '../test/platform';
import { Client } from './client';
import { noConversations } from './conversations';
import { noHistory } from './history';

const alice = { id: 'a', loginName: 'alice', displayName: 'Alice', picture: null };
const signedIn = { device: { id: 'd', name: 'Test' }, user: alice };
const link = 'https://meet.test/join#secret';

let server: FakeServer;
let client: Client;
let stop: () => void;
let visible: boolean;
let listeners: Set<() => void>;
let online: () => void;
let wake: () => void;
let pages: string[];
let badges: number[];
let sound: FakeSound;
let notifications: FakeNotifications;
let browser: FakeBrowser;

const open = (becomesMeeting: boolean) => {
  server = new FakeServer();
  visible = true;
  listeners = new Set();
  pages = [];
  badges = [];
  sound = new FakeSound();
  notifications = new FakeNotifications();
  browser = new FakeBrowser();
  const platform = fakePlatform(
    {
      isVisible: () => visible,
      badge: (count) => badges.push(count),
      onVisible: (listener) => {
        listeners.add(listener);
        return () => listeners.delete(listener);
      },
      onOnline: (listener) => {
        online = listener;
        return () => (online = () => undefined);
      },
      onWake: (listener) => {
        wake = listener;
        return () => (wake = () => undefined);
      },
      becomesMeeting,
      openMeetingPage: () => {
        pages.push('opened');
        return () => pages.push('closed');
      },
      enter: (address) => pages.push(address),
      leave: () => pages.push('left'),
      notifications,
    },
    sound,
    browser,
  );
  client = new Client(new Api({ fetch: server.fetch }), platform, () => 0.5);
  stop = client.start();
};

beforeEach(() => {
  vi.useFakeTimers();
  open(false);
});

afterEach(() => {
  stop();
  vi.useRealTimers();
});

const connect = async (current: ReturnType<typeof call> | null = null) => {
  expect(await server.answer(signedIn)).toBe('/me');
  await server.event('sync');
  await server.answer({ revision: 1, current });
};
const news = async (revision: number, current: ReturnType<typeof call> | null) => {
  await server.event('call', { revision });
  expect(await server.answer({ revision, current })).toBe('/calls/current');
};

test('finds out whether the device is signed in, also if the server is away at first', async () => {
  await server.answer({}, 503);
  expect(client.getState().account).toBe('checking');
  await vi.advanceTimersByTimeAsync(1000);
  await connect();
  expect(client.getState()).toEqual({
    account: 'signedIn',
    checkFailed: false,
    offeredCode: null,
    user: alice,
    own: null,
    online: new Set(),
    connected: true,
    newVersion: false,
    call: null,
    doubtful: false,
    link: null,
    alsoElsewhere: false,
    meetingFull: false,
    joinsHere: null,
    history: { ...noHistory, calls: [] },
    conversations: noConversations,
    contacts: null,
    devices: null,
    ringing: { sound: true, tone: 'classic', messageSound: true, messageTone: 'pop' },
    silenced: null,
    notifications: 'default',
    wakes: 'impossible',
    soundBlocked: false,
  });
});

test('a check that fails says so, and is tried again at once on request', async () => {
  await server.answer({}, 503);
  expect(client.getState()).toMatchObject({ account: 'checking', checkFailed: true });
  // Not only after the pause: now.
  client.checkAgain();
  await settle();
  await connect();
  expect(client.getState()).toMatchObject({ account: 'signedIn', checkFailed: false });
});

test('an address that does not answer as Nexus is not asked again by itself', async () => {
  await server.answer({}, 404);
  expect(client.getState()).toMatchObject({ account: 'checking', checkFailed: true });
  await vi.advanceTimersByTimeAsync(60_000);
  expect(server.requests).toHaveLength(0);
  // Back online, or woken up: the next attempt.
  online();
  await settle();
  expect(server.requests.map((request) => request.path)).toEqual(['/me']);
  await server.answer({}, 404);
  wake();
  await settle();
  await connect();
  expect(client.getState().account).toBe('signedIn');
});

test('trying again does nothing while a check has not failed', async () => {
  client.checkAgain();
  await settle();
  expect(server.requests.map((request) => request.path)).toEqual(['/me']);
  await connect();
  client.checkAgain();
  await settle();
  expect(server.requests).toHaveLength(0);
});

test('signs in with a code, and says why not', async () => {
  await server.answer({}, 401);
  expect(client.getState().account).toBe('signedOut');

  const refused = client.signIn('X', 'Test');
  const type = 'urn:meety-nexus:code-not-valid';
  await Promise.all([
    expect(refused).rejects.toMatchObject({ type }),
    server.answer({ type }, 400),
  ]);
  expect(client.getState().account).toBe('signedOut');

  const done = client.signIn('CODE', 'My browser');
  expect(server.requests[0]?.content).toEqual({ code: 'CODE', deviceName: 'My browser' });
  await server.answer(signedIn, 201);
  await done;
  expect(client.getState()).toMatchObject({ account: 'signedIn', user: alice });
  expect(server.streams).toHaveLength(1);
});

test('another tab has signed in: no second device', async () => {
  await server.answer({}, 401);
  const done = client.signIn('CODE', 'Test');
  await server.answer({ type: 'urn:meety-nexus:already-signed-in' }, 409);
  expect(await server.answer(signedIn)).toBe('/me');
  await done;
  expect(client.getState().account).toBe('signedIn');
});

test('a device that was removed forgets everything', async () => {
  await connect({ ...call('1', 'ready', 4), onThisDevice: true });
  await server.answer({ url: link });
  server.streams.at(-1)?.send('event: call\ndata: {"revision":9}\n\n');
  await settle();
  await server.answer({}, 401);
  expect(client.getState()).toEqual({
    account: 'signedOut',
    checkFailed: false,
    offeredCode: null,
    user: null,
    own: null,
    online: new Set(),
    connected: false,
    newVersion: false,
    call: null,
    doubtful: false,
    link: null,
    alsoElsewhere: false,
    meetingFull: false,
    joinsHere: null,
    history: noHistory,
    conversations: noConversations,
    contacts: null,
    devices: null,
    ringing: null,
    silenced: null,
    notifications: 'default',
    wakes: 'impossible',
    soundBlocked: false,
  });
});

test('reports ringing once the page is visible, and repeats it until it arrives', async () => {
  sound.ready = false;
  visible = false;
  await connect(call('1', 'connecting', 1));
  const end = client.present('1');
  await vi.advanceTimersByTimeAsync(5000);
  expect(server.requests).toHaveLength(0);

  visible = true;
  listeners.forEach((listener) => listener());
  await settle();
  expect(await server.answer({}, 503)).toBe('/calls/1/ringing');
  await vi.advanceTimersByTimeAsync(1000);
  const ringing = call('1', 'ringing', 2);
  expect(await server.answer({ revision: 2, current: ringing, call: ringing })).toBe(
    '/calls/1/ringing',
  );
  expect(client.getState().call?.state).toBe('ringing');
  await vi.advanceTimersByTimeAsync(5000);
  expect(server.requests).toHaveLength(0);
  end();
});

test('a call that is gone before anybody saw it is not reported', async () => {
  visible = false;
  await connect(call('1', 'connecting', 1));
  client.present('1')();
  visible = true;
  listeners.forEach((listener) => listener());
  await settle();
  expect(server.requests).toHaveLength(0);
});

test('a start without an answer is repeated with the same ID', async () => {
  await connect();
  const done = client.call('b', 'video');
  const first = server.requests[0]?.content;
  expect(first).toMatchObject({ userId: 'b', type: 'video' });
  server.requests.shift()?.fail();
  await vi.advanceTimersByTimeAsync(1000);
  expect(server.requests[0]?.content).toEqual(first);
  const started = { ...call('1', 'connecting', 1), role: 'caller' };
  await server.answer({ revision: 2, current: started, call: started });
  await done;
  expect(client.getState().call?.id).toBe('1');

  // A refusal is an answer.
  const refused = client.call('b', 'video');
  await Promise.all([
    expect(refused).rejects.toMatchObject({ status: 429 }),
    server.answer({}, 429),
  ]);
  await vi.advanceTimersByTimeAsync(5000);
  expect(server.requests).toHaveLength(0);
});

test('a start without an answer is not repeated for the next account, and signing out cancels it', async () => {
  await connect();
  const done = client.call('b', 'video');
  const start = server.requests.shift();
  start?.fail();
  const out = client.signOut();
  expect(await server.answer(null, 204)).toBe('/devices/current');
  await out;
  const back = client.signIn('CODE-1234', 'Test');
  expect(await server.answer({ ...signedIn, user: { ...alice, id: 'c' } })).toBe('/devices');
  await back;
  await server.event('sync');
  await server.answer({ revision: 1, current: null });
  await vi.advanceTimersByTimeAsync(5000);
  expect(server.requests.map(({ path }) => path)).not.toContain('/calls');
  await expect(done).resolves.toBeUndefined();

  // A start that is under way when the device signs out.
  const second = client.call('b', 'audio');
  const outAgain = client.signOut();
  const [pending, signingOut] = server.requests.splice(0);
  expect([pending?.path, signingOut?.path]).toEqual(['/calls', '/devices/current']);
  signingOut?.answer(204, null);
  await settle();
  await outAgain;
  expect(pending?.signal?.aborted).toBe(true);
  await expect(second).resolves.toBeUndefined();
});

test('fetches the link on the device that has the call, until it has it, and forgets it', async () => {
  await connect({ ...call('1', 'provisioning', 3), onThisDevice: true });
  await news(2, { ...call('1', 'ready', 4), onThisDevice: true });
  expect(await server.answer({}, 503)).toBe('/calls/1/join');
  expect(client.getState().link).toBeNull();
  await vi.advanceTimersByTimeAsync(1000);
  expect(await server.answer({ url: link })).toBe('/calls/1/join');
  expect(client.getState().link).toBe(link);

  await news(3, null);
  await server.answer({ call: { ...call('1', 'ended', 5, null), onThisDevice: true } });
  expect(client.getState()).toMatchObject({ call: { state: 'ended' }, link: null });
});

test('a link held for the ready call is renewed before it expires, and at once after sleep', async () => {
  await connect({ ...call('1', 'provisioning', 3), onThisDevice: true });
  await news(2, { ...call('1', 'ready', 4), onThisDevice: true });
  expect(await server.answer({ url: link, expiresInSeconds: 900 })).toBe('/calls/1/join');
  await vi.advanceTimersByTimeAsync(839_000);
  expect(server.requests).toHaveLength(0);
  await vi.advanceTimersByTimeAsync(1000); // A minute before it expires.
  expect(client.getState().link).toBe(link); // The old one until the new one is there.
  expect(await server.answer({ url: `${link}2`, expiresInSeconds: 900 })).toBe('/calls/1/join');
  expect(client.getState().link).toBe(`${link}2`);

  wake();
  const asked = server.requests.find((request) => request.path === '/calls/1/join');
  expect(asked).toBeDefined();
  expect(client.getState().link).toBeNull(); // Perhaps expired while the computer slept.
  asked?.answer(200, { url: `${link}3`, expiresInSeconds: 900 });
  await settle();
  expect(client.getState().link).toBe(`${link}3`);
});

test('a full meeting is said while the client asks again, until there is a place', async () => {
  await connect({ ...call('1', 'provisioning', 3), onThisDevice: true });
  await news(2, { ...call('1', 'ready', 4), onThisDevice: true });
  expect(await server.answer({ type: 'urn:meety-nexus:meeting-full' }, 503)).toBe('/calls/1/join');
  expect(client.getState()).toMatchObject({ link: null, meetingFull: true });
  await vi.advanceTimersByTimeAsync(1000);
  expect(await server.answer({ type: 'urn:meety-nexus:unavailable' }, 503)).toBe('/calls/1/join');
  expect(client.getState().meetingFull).toBe(false); // An outage is no full meeting.
  await vi.advanceTimersByTimeAsync(2000);
  expect(await server.answer({ url: link })).toBe('/calls/1/join');
  expect(client.getState()).toMatchObject({ link, meetingFull: false });
});

test('no link for a call on another device, nor for one that has ended meanwhile', async () => {
  await connect(call('1', 'ready', 4));
  expect(server.requests).toHaveLength(0);

  await news(2, { ...call('2', 'ready', 4), onThisDevice: true });
  await server.event('call', { revision: 3 });
  const [join, fetching] = server.requests.splice(0);
  fetching?.answer(200, { revision: 3, current: call('3', 'connecting', 1) });
  await settle();
  join?.answer(200, { url: link });
  await settle();
  expect(client.getState()).toMatchObject({ call: { id: '3' }, link: null });
});

test('stopping ends the stream, and a page that is seen again checks its connection', async () => {
  await connect();
  await vi.advanceTimersByTimeAsync(1000);
  expect(listeners.size).toBe(1);
  const before = server.streams.length;
  vi.spyOn(performance, 'now').mockReturnValue(performance.now() + 60_000); // asleep
  listeners.forEach((listener) => listener());
  await vi.advanceTimersByTimeAsync(1500);
  expect(server.streams.length).toBeGreaterThan(before);

  stop();
  expect(server.streams.at(-1)?.aborted).toBe(true);
  expect(listeners.size).toBe(0);
});

test('the network returns: the next attempt is made at once', async () => {
  await connect();
  server.refuseStreams = () => new Response('{}', { status: 502 });
  await vi.advanceTimersByTimeAsync(40_000);
  server.refuseStreams = null;
  const before = server.attempts.length;
  online();
  await settle();
  expect(server.attempts).toHaveLength(before + 1);
  await server.event('sync');
  expect(client.getState().connected).toBe(true);
  expect(server.streamIds.size).toBe(1); // So the server can drop the broken ones.
});

describe('without news', () => {
  test.each([
    ['connecting', 20],
    ['ringing', 45],
  ] as const)(
    'a call that is %s is presented until its deadline and no longer',
    async (state, left) => {
      await connect(call('1', state, 1, left));
      expect(sound.playing).toEqual(['classic']);
      server.refuseStreams = () => new Response('{}', { status: 502 });
      await vi.advanceTimersByTimeAsync(left * 1000 - 1);
      expect(client.getState()).toMatchObject({ connected: false, doubtful: false });
      expect(sound.playing).toEqual(['classic']);
      await vi.advanceTimersByTimeAsync(1);
      expect(client.getState()).toMatchObject({ doubtful: true, call: { state } });
      expect(sound.playing).toEqual([]);

      // Back again: the caller had cancelled.
      server.refuseStreams = null;
      online();
      await settle();
      await server.event('sync');
      await server.answer({ revision: 5, current: null });
      await server.answer({ call: call('1', 'cancelled', 3, null) });
      expect(client.getState()).toMatchObject({ doubtful: false, call: { state: 'cancelled' } });
      expect(sound.playing).toEqual([]);
    },
  );

  test('a later deadline counts instead of the first one', async () => {
    await connect(call('1', 'connecting', 1, 20));
    await vi.advanceTimersByTimeAsync(10_000);
    await news(2, call('1', 'ringing', 2, 45));
    server.refuseStreams = () => new Response('{}', { status: 502 });
    await vi.advanceTimersByTimeAsync(44_999);
    expect(sound.playing).toEqual(['classic']);
    await vi.advanceTimersByTimeAsync(1);
    expect(sound.playing).toEqual([]);
  });

  test('the recipient comes back in time: it rings', async () => {
    await connect();
    server.refuseStreams = () => new Response('{}', { status: 502 });
    await vi.advanceTimersByTimeAsync(15_000);
    expect(client.getState().connected).toBe(false);
    server.refuseStreams = null;
    await vi.advanceTimersByTimeAsync(10_000);
    await server.event('sync');
    await server.answer({ revision: 2, current: call('1', 'connecting', 1, 3) });
    expect(sound.playing).toEqual(['classic']);
  });
});

test('after sleeping nothing rings until the server has said what is true', async () => {
  await connect(call('1', 'ringing', 2, 45));
  expect(sound.playing).toEqual(['classic']);
  wake();
  expect(client.getState()).toMatchObject({ doubtful: true });
  expect(sound.playing).toEqual([]);
  await settle();
  expect(server.streams.map(({ aborted }) => aborted)).toEqual([true, false]);
  await server.event('sync');
  expect(sound.playing).toEqual([]);
  await server.answer({ revision: 1, current: call('1', 'ringing', 2, 30) });
  expect(client.getState()).toMatchObject({ doubtful: false });
  expect(sound.playing).toEqual(['classic']);
});

test('the search text arrives as it was typed', async () => {
  await connect();
  const found = client.search('a&b #ö');
  expect(await server.answer({ users: [] })).toBe(`/users?search=${encodeURIComponent('a&b #ö')}`);
  await expect(found).resolves.toEqual([]);
});

test('calling and accepting open the page for the meeting in the click itself', async () => {
  await connect(call('1', 'ringing', 2));
  const accepted = client.act('1', 'accept');
  expect(pages).toEqual(['opened']);
  const mine = { ...call('1', 'provisioning', 3), onThisDevice: true };
  await server.answer({ revision: 2, current: mine, call: mine });
  await accepted;
  expect(pages).toEqual(['opened']);

  // This page stays where it is.
  await news(3, { ...mine, state: 'ready', version: 4 });
  await server.answer({ url: link });
  expect(client.getState().link).toBe(link);
  const over = client.act('1', 'hang-up');
  await server.answer({
    revision: 4,
    current: null,
    call: { ...mine, state: 'ended', version: 5 },
  });
  await over;
  expect(pages).toEqual(['opened']);

  const refused = client.call('b', 'audio');
  expect(pages).toEqual(['opened', 'opened']);
  await Promise.all([
    expect(refused).rejects.toMatchObject({ status: 429 }),
    server.answer({}, 429),
  ]);
  expect(pages).toEqual(['opened', 'opened', 'closed']);
});

describe('the page that becomes the meeting', () => {
  beforeEach(() => {
    stop();
    open(true);
  });

  test('waits for the call and then shows the meeting', async () => {
    await connect();
    await news(2, { ...call('1', 'ringing', 2), role: 'caller', onThisDevice: true });
    await vi.advanceTimersByTimeAsync(10_500);
    await news(3, { ...call('1', 'ready', 4), role: 'caller', onThisDevice: true });
    expect(pages).toEqual([]);
    await server.answer({ url: link });
    expect(pages).toEqual([link]);
    expect(server.streams.at(-1)?.aborted).toBe(true); // Nothing closes it any more.
  });

  test('closes if the call comes to nothing', async () => {
    await connect({ ...call('1', 'ringing', 2), role: 'caller', onThisDevice: true });
    await news(2, null);
    await server.answer({ call: { ...call('1', 'declined', 3, null), role: 'caller' } });
    expect(pages).toEqual(['left']);
  });

  test('closes if another device was faster', async () => {
    await connect(call('1', 'ringing', 2));
    expect(pages).toEqual([]);
    await news(2, call('1', 'provisioning', 3));
    expect(pages).toEqual(['left']);
  });

  test('closes if no call comes', async () => {
    await connect();
    await vi.advanceTimersByTimeAsync(9_000);
    expect(pages).toEqual([]);
    await vi.advanceTimersByTimeAsync(1_000);
    expect(pages).toEqual(['left']);
  });
});

describe('the history', () => {
  const history = () => client.getState().history;
  const ids = () => history().calls?.map(({ id }) => id);
  const comeBack = async () => {
    visible = true;
    listeners.forEach((listener) => listener());
    await settle();
  };

  test('is fetched again after every change, but not during a call', async () => {
    server.history = page(1, [past('a')]);
    await connect();
    expect(ids()).toEqual(['a']);
    expect(server.histories).toEqual(['/calls']);

    await news(2, call('1', 'ringing', 2));
    await news(3, call('1', 'ready', 4));
    expect(server.histories).toHaveLength(1);
    server.history = page(4, [past('1'), past('a')]);
    await news(4, null);
    await server.answer({ call: call('1', 'ended', 5, null) });
    expect(ids()).toEqual(['1', 'a']);
    expect(server.histories).toHaveLength(2);
  });

  test('is fetched until that succeeds, and again after a lost connection', async () => {
    server.history = null;
    await connect();
    expect(history().calls).toBeNull();
    server.history = page(1, [past('a')]);
    await vi.advanceTimersByTimeAsync(1000);
    expect(ids()).toEqual(['a']);

    const before = server.histories.length;
    await vi.advanceTimersByTimeAsync(14_000); // The stream is silent; the client opens another one.
    await server.event('sync');
    expect(await server.answer({ revision: 1, current: null })).toBe('/calls/current');
    expect(server.histories.length).toBe(before + 1);
  });

  test('a missed call is new until somebody has looked at the history, and marked until they return', async () => {
    visible = false;
    server.history = page(1, [past('a', true)], { newMissed: 1 });
    await connect();
    expect(history()).toMatchObject({ unseen: 1, fresh: new Set(['a']) });
    expect(badges.at(-1)).toBe(1);
    const stopLooking = client.lookAtHistory();
    await settle();
    expect(server.requests).toHaveLength(0);

    stopLooking();
    await comeBack();
    expect(server.requests).toHaveLength(0); // The page is seen, but not the history.

    client.lookAtHistory();
    await settle();
    expect(server.requests[0]?.content).toEqual({ revision: 1 });
    server.history = page(2, [past('a')]);
    expect(await server.answer({ revision: 2, current: null, call: null })).toBe('/calls/seen');
    const refused = client.clearHistory();
    await Promise.all([
      expect(refused).rejects.toMatchObject({ status: 503 }),
      server.answer({}, 503).then((path) => expect(path).toBe('/calls?revision=2')),
    ]);
    await news(2, null);
    expect(history()).toMatchObject({ unseen: 0, fresh: new Set(['a']) });
    expect(badges.at(-1)).toBe(0);

    await comeBack();
    expect(history().fresh.size).toBe(0);
  });

  test('seen on another device: not marked here', async () => {
    visible = false;
    server.history = page(1, [past('a', true)], { newMissed: 1 });
    await connect();
    server.history = page(2, [past('a')]);
    await news(2, null);
    expect(history()).toMatchObject({ unseen: 0, fresh: new Set() });
    await comeBack();
    expect(server.requests).toHaveLength(0);
  });

  test('the icon follows every count of the server, also one that this page had already', async () => {
    // Meanwhile the service worker may have put a missed call on it, which another device has seen.
    server.history = page(1, []);
    await connect();
    server.history = page(2, []);
    await news(2, null);
    expect(badges.filter((count) => count === 0).length).toBeGreaterThanOrEqual(2);

    const out = client.signOut();
    expect(await server.answer(null, 204)).toBe('/devices/current');
    await out;
    expect(badges.at(-1)).toBe(0);
  });

  /** A server with these calls, newest first, in pages of two. */
  const pages = (revision: number, calls: PastCall[]) => (path: string) => {
    const before = new URLSearchParams(path.split('?')[1]).get('before');
    const from = before ? calls.findIndex(({ id }) => id === before) + 1 : 0;
    return page(revision, calls.slice(from, from + 2), { more: calls.length > from + 2 });
  };
  const named = (id: string, displayName: string, canCall = true) =>
    past(id, false, { otherUser: { id: `u${id}`, displayName, picture: null }, canCall });

  test('older calls on the screen are fetched again when something has changed', async () => {
    server.history = pages(
      1,
      ['e', 'd', 'c', 'b'].map((id) => named(id, 'Bob')),
    );
    await connect();
    await client.olderCalls();
    expect([ids(), history().more]).toEqual([['e', 'd', 'c', 'b'], false]);

    // Renamed, then removed: the older page shows it too.
    server.history = pages(2, [
      named('e', 'Bob'),
      named('d', 'Bob'),
      named('c', 'Rob'),
      named('b', 'Bob'),
    ]);
    await news(2, null);
    expect(history().calls?.[2]?.otherUser?.displayName).toBe('Rob');
    server.history = pages(3, [
      named('e', 'Bob'),
      named('d', 'Bob'),
      named('c', 'Removed', false),
      named('b', 'Bob'),
    ]);
    await news(3, null);
    expect(history().calls?.[2]).toMatchObject({ canCall: false });

    // Kept no longer.
    server.history = pages(
      4,
      ['e', 'd', 'c'].map((id) => named(id, 'Bob')),
    );
    await news(4, null);
    expect([ids(), history().more]).toEqual([['e', 'd', 'c'], false]);

    // A new call: nothing twice, nothing missing, as many as before.
    server.history = pages(
      5,
      ['f', 'e', 'd', 'c'].map((id) => named(id, 'Bob')),
    );
    await news(5, null);
    expect([ids(), history().more]).toEqual([['f', 'e', 'd', 'c'], false]);
    expect(server.histories.slice(-2)).toEqual(['/calls', '/calls?before=e']);

    // Only the first page is left.
    server.history = pages(
      6,
      ['f', 'e'].map((id) => named(id, 'Bob')),
    );
    await news(6, null);
    expect([ids(), history().more]).toEqual([['f', 'e'], false]);
  });

  test('an older page that comes after a refresh is thrown away', async () => {
    server.history = page(1, [named('b', 'Bob')], { more: true });
    await connect();
    let arrive: (late: ReturnType<typeof page>) => void = () => undefined;
    server.history = new Promise((resolve) => (arrive = resolve));
    const older = client.olderCalls();
    server.history = page(2, [named('b', 'Bob')], { more: true });
    await news(2, null);
    arrive(page(1, [named('a', 'Old name')]));
    await older;
    expect([ids(), history().more]).toEqual([['b'], true]);
  });

  test('"Show older" during a refresh: the refresh brings them, and they stay', async () => {
    const all = ['f', 'e', 'd', 'c', 'b', 'a'].map((id) => named(id, 'Bob'));
    server.history = pages(1, all);
    await connect();
    let release: () => void = () => undefined;
    const held = new Promise<void>((resolve) => (release = resolve));
    const later = pages(2, all);
    server.history = (path) => (path === '/calls' ? held.then(() => later(path)) : later(path));
    await news(2, null); // the refresh waits for its first page
    await client.olderCalls();
    expect(server.histories.at(-1)).toBe('/calls'); // asked nothing of its own
    release();
    await settle();
    expect([ids(), history().more]).toEqual([['f', 'e', 'd', 'c'], true]);
    expect(server.histories.slice(-2)).toEqual(['/calls', '/calls?before=e']);
  });

  test('a refresh fetches at most five pages again, and the rest can be loaded again', async () => {
    const all = 'abcdefghijklmnop'
      .split('')
      .reverse()
      .map((id) => named(id, 'Bob'));
    server.history = pages(1, all);
    await connect();
    for (let i = 0; i < 6; i++) {
      await client.olderCalls();
    }
    expect(ids()).toHaveLength(14);
    const before = server.histories.length;
    server.history = pages(2, all);
    await news(2, null);
    expect(server.histories.length - before).toBe(5);
    expect([ids(), history().more]).toEqual([all.slice(0, 10).map(({ id }) => id), true]);
    await client.olderCalls();
    expect(ids()).toHaveLength(12);
  });

  test('"Show older" during a refresh that stops at five pages still brings the next page', async () => {
    const all = 'abcdefghijklmnop'
      .split('')
      .reverse()
      .map((id) => named(id, 'Bob'));
    server.history = pages(1, all);
    await connect();
    for (let i = 0; i < 6; i++) {
      await client.olderCalls();
    }
    let release: () => void = () => undefined;
    const held = new Promise<void>((resolve) => (release = resolve));
    const later = pages(2, all);
    server.history = (path) => (path === '/calls' ? held.then(() => later(path)) : later(path));
    await news(2, null);
    await client.olderCalls(); // One click while the refresh waits.
    release();
    await settle();
    expect([ids(), history().more]).toEqual([all.slice(0, 12).map(({ id }) => id), true]);
  });

  test('pages that do not move on, or come from another revision, end the paging', async () => {
    const first = [named('b', 'Bob'), named('a', 'Bob')];
    server.history = (path) =>
      page(1, path === '/calls' ? first : [named('a', 'Bob')], { more: true });
    await connect();
    await client.olderCalls();
    expect([ids(), history().more]).toEqual([['b', 'a'], false]);

    // On a refresh with two rows wanted and one page of one row: the older page is of another revision.
    server.history = (path) =>
      path === '/calls'
        ? page(2, [named('b', 'Bob')], { more: true })
        : page(3, [named('a', 'Renamed')], { more: false });
    await news(2, null);
    expect([ids(), history().more]).toEqual([['b'], true]);
  });

  test('an answer about all calls does not land among the missed ones', async () => {
    server.history = page(1, [past('b')], { more: true });
    await connect();
    let arrive: (late: ReturnType<typeof page>) => void = () => undefined;
    server.history = new Promise((resolve) => (arrive = resolve));
    const older = client.olderCalls();
    server.history = page(1, [past('b')]);
    client.filterHistory(true);
    expect(history()).toMatchObject({ missedOnly: true, calls: null });
    await settle();
    expect(server.histories.at(-1)).toBe('/calls?missed=true');
    arrive(page(1, [past('a')]));
    await older;
    expect(ids()).toEqual(['b']);
  });

  test('clearing names what was on the screen', async () => {
    server.history = page(7, [past('a')]);
    await connect();
    const refused = client.clearHistory();
    server.history = page(8, [past('b'), past('a')]);
    const type = 'urn:meety-nexus:history-changed';
    expect(server.requests[0]?.path).toBe('/calls?revision=7');
    await Promise.all([
      expect(refused).rejects.toMatchObject({ type }),
      server.answer({ type, revision: 8, current: null, call: null }, 409),
    ]);
    expect(ids()).toEqual(['b', 'a']);

    const cleared = client.clearHistory();
    server.history = page(9, []);
    expect(await server.answer({ revision: 9, current: null, call: null })).toBe(
      '/calls?revision=8',
    );
    await cleared;
    expect(ids()).toEqual([]);
  });

  test('is of no interest to the page that becomes the meeting', async () => {
    stop();
    open(true);
    await connect();
    expect(server.histories).toEqual([]);
  });
});

describe('ringing', () => {
  test('a hidden page that can be heard reports that it rings', async () => {
    visible = false;
    await connect(call('1', 'connecting', 1));
    client.present('1');
    await settle();
    expect(sound.playing).toEqual(['classic']);
    expect(server.requests.map(({ path }) => path)).toEqual(['/calls/1/ringing']);
  });

  test('a hidden page without sound reports as soon as the system shows the call', async () => {
    visible = false;
    sound.ready = false;
    await connect(call('1', 'connecting', 1));
    client.present('1');
    await settle();
    expect(server.requests).toHaveLength(0);
    await client.allowNotifications();
    await settle();
    expect(client.getState().notifications).toBe('granted');
    expect(notifications.shown).toHaveLength(1);
    expect(server.requests.map(({ path }) => path)).toEqual(['/calls/1/ringing']);
    void client.act('1', 'decline').catch(() => undefined);
    expect(notifications.shown).toEqual([]);
  });

  test('answering and muting end the sound at once, in all pages of the browser', async () => {
    const told = vi.fn();
    browser.silence.add(told);
    await connect(call('1', 'ringing', 2));
    expect(sound.playing).toEqual(['classic']);
    client.silence('1');
    expect([sound.playing, client.getState().silenced, told.mock.calls]).toEqual([
      [],
      '1',
      [['1']],
    ]);
    expect(server.requests).toHaveLength(0); // The call goes on.

    await news(3, call('2', 'ringing', 2));
    expect(sound.playing).toEqual(['classic']);
    browser.silence.forEach((listener) => listener('2')); // From another page.
    expect(sound.playing).toEqual([]);

    await news(4, call('3', 'ringing', 2));
    void client.act('3', 'decline').catch(() => undefined);
    expect(sound.playing).toEqual([]);
  });

  test('a device that was removed is silent, and the next user has settings of their own', async () => {
    sound.ready = false;
    stop();
    stop = client.start();
    server.requests.shift(); // Of the first start.
    server.settings = { version: 1, settings: { 'web.ringtone': 'soft' } };
    await connect(call('1', 'ringing', 2));
    expect(client.getState()).toMatchObject({ ringing: { tone: 'soft' }, soundBlocked: true });
    await server.event('call', { revision: 2 });
    await server.answer({}, 401);
    expect(client.getState()).toMatchObject({ ringing: null, soundBlocked: true });

    server.settings = { version: 1, settings: {} };
    void client.signIn('CODE', 'Test');
    await settle();
    await server.answer(signedIn, 201);
    await server.event('sync');
    await server.answer({ revision: 1, current: null });
    expect(client.getState().ringing).toEqual({
      sound: true,
      tone: 'classic',
      messageSound: true,
      messageTone: 'pop',
    });
  });

  test('the page that does not become a meeting falls silent', async () => {
    stop();
    open(true);
    const mine = { role: 'caller', onThisDevice: true } as const;
    await connect({ ...call('1', 'ringing', 2), ...mine });
    expect(sound.playing).toEqual(['waiting']);
    await news(2, null);
    await server.answer({ call: { ...call('1', 'declined', 3), ...mine } });
    expect([pages, sound.playing]).toEqual([['left'], []]);
  });

  test('leaving the page ends the sound', async () => {
    await connect(call('1', 'ringing', 2));
    stop();
    expect(sound.playing).toEqual([]);
  });

  test('a setting from another device counts for the call that rings', async () => {
    await connect(call('1', 'ringing', 2));
    server.settings = { version: 1, settings: { 'ring.sound': 'off' } };
    await news(2, call('1', 'ringing', 2));
    expect(sound.playing).toEqual([]);
    expect(client.getState().ringing?.sound).toBe(false);
  });
});

test('knows who is connected while somebody looks, and forgets it without a connection', async () => {
  server.online = ['b'];
  await connect();
  expect(client.getState().online.size).toBe(0); // Nobody looks.
  const leave = client.watchOnline();
  await settle();
  expect([...client.getState().online]).toEqual(['b']);
  server.online = ['b', 'c'];
  await server.event('presence');
  expect([...client.getState().online]).toEqual(['b', 'c']);
  server.refuseStreams = () => new Response(null, { status: 503 });
  wake();
  await settle();
  expect(client.getState()).toMatchObject({ connected: false, online: new Set() });
  leave();
});

test('what the user decided on another device arrives here, with the new picture', async () => {
  await connect();
  const leave = client.watchOwn();
  await settle();
  expect(client.getState().own).toMatchObject({ email: null, showsPresence: true });
  const user = { ...alice, picture: 'v2' };
  server.account = ownAccount({ user, email: 'alice@example.com' });
  await news(2, null);
  expect(client.getState()).toMatchObject({ user, own: { email: 'alice@example.com' } });
  leave();
});

test('a server before 0.4.4 has nothing to decide, and is not asked again and again', async () => {
  server.account = null;
  await connect();
  client.watchOwn();
  client.watchOnline();
  await vi.advanceTimersByTimeAsync(60_000);
  expect(client.getState()).toMatchObject({ account: 'signedIn', own: null, online: new Set() });
  expect(await client.signsInByEmail(new AbortController().signal)).toBe(false);
});

test('a page that stays open learns of a new build of the server after the next connection', async () => {
  stop();
  server = new FakeServer();
  server.build = { version: '0.4.6-dev', commit: 'a' };
  client = new Client(
    new Api({ fetch: server.fetch }),
    fakePlatform({ reload: () => undefined }),
    () => 0.5,
  );
  stop = client.start();
  await connect();
  await settle();
  expect(client.getState().newVersion).toBe(false);

  server.build = { version: '0.4.6-dev', commit: 'b' }; // Updated: the server has restarted.
  server.streams.at(-1)?.end();
  await vi.advanceTimersByTimeAsync(15_000); // The next attempt.
  await server.event('sync');
  await server.answer({ revision: 1, current: null });
  await settle();
  expect(client.getState().newVersion).toBe(true);
});

test('a browser with push is registered after the start and drops it when signing out; others are not asked', async () => {
  expect(client.getState().wakes).toBe('impossible'); // The fake platform has no push, like the desktop program.
  stop();
  const asked: string[] = [];
  const unsubscribed = vi.fn(() => Promise.resolve());
  const wakeFetch: typeof fetch = (input, init) => {
    asked.push(`${init?.method ?? 'GET'} ${String(input)}`);
    return Promise.resolve(
      init?.method !== 'GET'
        ? new Response(null, { status: 204 })
        : new Response(
            JSON.stringify({
              providers: [
                { id: 'web-push', options: { applicationServerKey: 'BKey' }, registered: true },
              ],
            }),
          ),
    );
  };
  server = new FakeServer();
  const push = {
    state: 'possible' as const,
    current: () =>
      Promise.resolve({ subscription: { endpoint: 'https://fcm.googleapis.com/x' }, key: 'BKey' }),
    subscribe: () => Promise.reject(new Error('Not wanted here.')),
    unsubscribe: unsubscribed,
    settle: vi.fn(() => Promise.resolve()),
  };
  client = new Client(
    new Api({ fetch: server.fetch }),
    fakePlatform({ push }),
    () => 0.5,
    new WakeApi(wakeFetch),
  );
  stop = client.start();
  await connect();
  await settle();
  expect(client.getState().wakes).toBe('on');
  expect(asked).toEqual([
    'GET /api/v1/devices/current/notifications',
    'PUT /api/v1/devices/current/notifications/web-push',
  ]);

  const out = client.signOut();
  expect(await server.answer(null, 204)).toBe('/devices/current');
  await out;
  await settle();
  expect(unsubscribed).toHaveBeenCalledOnce();
  expect(push.settle).toHaveBeenLastCalledWith(null); // What the service worker shows goes too.
  expect(client.getState().wakes).toBe('impossible');
});
