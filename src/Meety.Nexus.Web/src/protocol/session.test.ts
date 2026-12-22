import { Api } from './api';
import { Session } from './session';
import { call, FakeServer, ownAccount, settle } from '../test/fakeServer';
import type { CallData, OwnAccount } from './types';

let server: FakeServer;
let session: Session;

beforeEach(() => {
  vi.useFakeTimers();
  server = new FakeServer();
  session = new Session(new Api({ fetch: server.fetch }), () => 0.5);
});

afterEach(() => {
  session.stop();
  vi.useRealTimers();
});

const connect = async (revision = 1, current: CallData | null = null) => {
  session.start();
  await settle();
  await server.event('sync');
  await server.answer({ revision, current });
};

test('fetches after sync and after news, and counts the deadline from the moment of asking', async () => {
  session.start();
  await settle();
  expect(session.getSnapshot()).toEqual({
    connection: 'connecting',
    upToDate: false,
    call: null,
    revision: null,
    settingsVersion: null,
    presence: null,
    conversations: null,
    changedConversations: null,
  });
  await server.event('sync');
  expect(session.getSnapshot()).toMatchObject({ connection: 'connected', upToDate: false });
  await server.answer({ revision: 1, current: null });
  expect(session.getSnapshot()).toEqual({
    connection: 'connected',
    upToDate: true,
    call: null,
    revision: 1,
    settingsVersion: 0,
    presence: 1,
    conversations: 1,
    changedConversations: null,
  });

  // The conversations that have changed come with the news; none named or not understood: all may have.
  const id = '0196a5b4-7c3d-7e8f-9a0b-1c2d3e4f5a6b';
  await server.event('conversations', { ids: [id] });
  expect(session.getSnapshot()).toMatchObject({ conversations: 2, changedConversations: [id] });
  await server.event('conversations', {});
  expect(session.getSnapshot()).toMatchObject({ conversations: 3, changedConversations: null });
  await server.event('conversations', { ids: [42] });
  expect(session.getSnapshot()).toMatchObject({ conversations: 4, changedConversations: null });

  const changes = vi.fn();
  session.subscribe(changes);
  await server.event('call', { revision: 2 });
  expect(session.getSnapshot().upToDate).toBe(false);
  const asked = performance.now();
  await vi.advanceTimersByTimeAsync(1500);
  expect(await server.answer({ revision: 2, current: call('a', 'connecting', 1, 18) })).toBe(
    '/calls/current',
  );
  expect(session.getSnapshot()).toMatchObject({
    upToDate: true,
    call: { id: 'a', endsAt: asked + 18_000 },
  });
  expect(changes).toHaveBeenCalled();

  await server.event('call', { revision: 2 }); // known already
  await server.event('heartbeat');
  expect(server.requests).toHaveLength(0);
});

test('asks once more if news arrive while it is asking, never twice at a time', async () => {
  await connect();
  for (const revision of [2, 3, 4]) {
    await server.event('call', { revision });
  }
  expect(server.requests).toHaveLength(1);
  await server.answer({ revision: 2, current: call('a', 'connecting', 1) });
  expect(session.getSnapshot()).toMatchObject({ upToDate: false, call: { version: 1 } });
  expect(server.requests).toHaveLength(1);
  await server.answer({ revision: 4, current: call('a', 'ringing', 2) });
  expect(session.getSnapshot()).toMatchObject({ upToDate: true, call: { state: 'ringing' } });
  expect(server.requests).toHaveLength(0);
});

test('a fetch that fails is repeated', async () => {
  await connect();
  await server.event('call', { revision: 2 });
  await server.answer({ type: 'x' }, 503);
  expect(server.requests).toHaveLength(0);
  expect(session.getSnapshot().upToDate).toBe(false);
  await vi.advanceTimersByTimeAsync(500);
  await server.answer({}, 500);
  await vi.advanceTimersByTimeAsync(1000);
  await server.answer({ revision: 2, current: call('a', 'ringing', 2) });
  expect(session.getSnapshot()).toMatchObject({ upToDate: true, call: { id: 'a' } });
});

test('asks how a call ended that has disappeared', async () => {
  await connect(1, call('a', 'ringing', 2));
  await server.event('call', { revision: 2 });
  await server.answer({ revision: 2, current: null });
  expect(await server.answer({ call: call('a', 'cancelled', 3, null) })).toBe('/calls/a');
  expect(session.getSnapshot()).toMatchObject({
    upToDate: true,
    call: { state: 'cancelled', endsAt: null },
  });
  session.dismiss('a');
  expect(session.getSnapshot().call).toBeNull();
});

test('a refused action says what is true, and does not throw', async () => {
  await connect(1, call('a', 'ringing', 2));
  const accepting = session.act('a', 'accept');
  await server.answer(
    { type: 'urn:x:call-moved-on', revision: 2, current: null, call: call('a', 'missed', 3, null) },
    409,
  );
  expect((await accepting).refused).toBe('urn:x:call-moved-on');
  expect(session.getSnapshot().call?.state).toBe('missed');
});

test('answers to requests from before a new stream do not change the screen', async () => {
  await connect(9, call('a', 'ringing', 2));
  const cancelling = session.act('a', 'cancel');
  await server.event('call', { revision: 10 });
  const [action, fetching] = server.requests.splice(0);
  await server.event('sync');
  expect(fetching?.signal?.aborted).toBe(true);
  action?.answer(200, { revision: 10, current: null, call: call('a', 'cancelled', 3, null) });
  expect((await cancelling).call?.state).toBe('cancelled');
  expect(session.getSnapshot().call?.state).toBe('ringing');
  await server.answer({ revision: 3, current: null }); // a restored server
  await server.answer({ call: call('a', 'failed', 4, null) });
  expect(session.getSnapshot()).toMatchObject({ upToDate: true, call: { state: 'failed' } });
});

test('a silent stream is replaced after 12 seconds, without the help of the browser', async () => {
  await connect();
  await vi.advanceTimersByTimeAsync(5000);
  await server.event('heartbeat');
  await vi.advanceTimersByTimeAsync(11_999);
  expect(session.getSnapshot().connection).toBe('connected');
  await vi.advanceTimersByTimeAsync(1);
  expect(session.getSnapshot()).toMatchObject({ connection: 'connecting', upToDate: false });
  expect(server.streams[0]?.aborted).toBe(true);
  await vi.advanceTimersByTimeAsync(500);
  expect(server.streams).toHaveLength(2);
});

test('waits longer after each failed attempt, and briefly again after a stream that worked', async () => {
  await connect();
  await server.event('heartbeat');
  server.refuseStreams = () => new Response('{}', { status: 502 });
  await vi.advanceTimersByTimeAsync(12_000);
  server.attempts = [performance.now()];
  await vi.advanceTimersByTimeAsync(60_000);
  const waits = server.attempts
    .slice(1)
    .map((at, index) => Math.round(at - (server.attempts[index] ?? 0)));
  expect(waits).toEqual([500, 1000, 2000, 4000, 8000, 10000, 10000, 10000, 10000]);

  // A stream without sync has failed too, after 5 seconds.
  server.refuseStreams = null;
  await vi.advanceTimersByTimeAsync(5500);
  const before = server.streams.length;
  expect(before).toBe(2);
  await vi.advanceTimersByTimeAsync(14_999);
  expect(server.streams).toHaveLength(before);
  await vi.advanceTimersByTimeAsync(1);
  expect(server.streams).toHaveLength(before + 1);

  await server.event('sync');
  await server.event('heartbeat');
  await vi.advanceTimersByTimeAsync(12_500);
  expect(server.streams).toHaveLength(before + 2);
});

test('a stream that breaks before its first heartbeat does not count as a success', async () => {
  await connect();
  await vi.advanceTimersByTimeAsync(12_500);
  expect(server.streams).toHaveLength(2);
  await server.event('sync');
  await vi.advanceTimersByTimeAsync(12_999);
  expect(server.streams).toHaveLength(2);
  await vi.advanceTimersByTimeAsync(1);
  expect(server.streams).toHaveLength(3);
});

test('check tries at once, but respects a waiting time of the server', async () => {
  server.refuseStreams = () => new Response('{}', { status: 502 });
  session.start();
  await vi.advanceTimersByTimeAsync(4000);
  const before = server.attempts.length;
  session.check();
  await settle();
  expect(server.attempts).toHaveLength(before + 1);

  server.refuseStreams = () =>
    new Response('{}', { status: 503, headers: { 'Retry-After': '30' } });
  session.check();
  await settle();
  const asked = server.attempts.length;
  session.check();
  await vi.advanceTimersByTimeAsync(29_999);
  expect(server.attempts).toHaveLength(asked);
  await vi.advanceTimersByTimeAsync(1);
  expect(server.attempts).toHaveLength(asked + 1);
});

test('check replaces a stream that is late, and leaves a good one alone', async () => {
  await connect();
  await vi.advanceTimersByTimeAsync(5000);
  session.check();
  await settle();
  expect(server.streams).toHaveLength(1);
  await vi.advanceTimersByTimeAsync(1500);
  session.check();
  await settle();
  expect(server.streams).toHaveLength(2);
});

test.each(['stream', 'fetch', 'action'])(
  'signed out by the answer to a %s: no further attempts',
  async (by) => {
    const refused = () => new Response('{"type":"urn:x:sign-in-required"}', { status: 401 });
    if (by === 'stream') {
      server.refuseStreams = refused;
      session.start();
      await settle();
    } else if (by === 'fetch') {
      session.start();
      await settle();
      await server.event('sync');
      await server.answer({}, 401);
    } else {
      await connect(1, call('a', 'ringing', 2));
      const action = expect(session.act('a', 'accept')).rejects.toMatchObject({ signedOut: true });
      await server.answer({}, 401);
      await action;
    }
    expect(session.getSnapshot().connection).toBe('signedOut');
    const attempts = server.attempts.length;
    await vi.advanceTimersByTimeAsync(60_000);
    expect(server.attempts).toHaveLength(attempts);
    expect(session.getSnapshot().connection).toBe('signedOut');
  },
);

test('news without a revision are no news: a new stream begins', async () => {
  await connect();
  await server.event('call', { revision: 'soon' });
  expect(server.streams.at(-1)?.aborted).toBe(true);
  expect(session.getSnapshot().connection).toBe('connecting');
  await vi.advanceTimersByTimeAsync(2000);
  expect(server.streams).toHaveLength(2);
});

test('a list that is none counts as a bad answer', async () => {
  const api = new Api({ fetch: server.fetch });
  const bad = expect(api.devices()).rejects.toMatchObject({ status: 502 });
  await server.answer({ devices: [{ id: 'd' }] });
  await bad;
  const people = expect(api.search('bo')).rejects.toMatchObject({ status: 502 });
  await server.answer({ users: [{ id: 'b', displayName: 'Bob' }] });
  await people;
  const meeting = expect(api.createMeeting()).rejects.toMatchObject({ status: 502 });
  await server.answer({ url: 'javascript:alert(1)' }, 201);
  await meeting;
  const planned = expect(api.createMeeting({ mailMe: true })).rejects.toMatchObject({
    status: 502,
  });
  await server.answer({ url: 'https://meety.example/m/k', mailedTo: 'alice@example.com' }, 201);
  await planned;
});

test('a planned meeting is sent with its order and comes back with its times', async () => {
  const api = new Api({ fetch: server.fetch });
  const order = {
    startsAt: '2027-01-14T09:30:00+01:00',
    endsAt: '2027-01-14T10:30:00+01:00',
    mailMe: true,
    invite: ['bob@example.com'],
  };
  const meeting = api.createMeeting(order);
  expect(server.requests[0]).toMatchObject({ path: '/meetings', content: order });
  const answer = {
    url: 'https://meety.example/m/k',
    startsAt: order.startsAt,
    endsAt: order.endsAt,
    mailedTo: ['alice@example.com', 'bob@example.com'],
  };
  await server.answer(answer, 201);
  await expect(meeting).resolves.toMatchObject(answer);
});

test('an account from before 0.4.5 sends no invitations', async () => {
  const api = new Api({ fetch: server.fetch });
  const features: Partial<OwnAccount['features']> = { ...ownAccount().features };
  delete features.invitations;
  server.account = { ...ownAccount(), features: features as OwnAccount['features'] };
  await expect(api.account()).resolves.toMatchObject({ features: { invitations: false } });
});
