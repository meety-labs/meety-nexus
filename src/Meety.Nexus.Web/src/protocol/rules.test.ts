import { Api } from './api';
import { CallOnScreen } from './callOnScreen';
import { EventText } from './eventText';
import { type Call, type CallState, isOver } from './types';
import { waitAfter } from './waits';

const call = (id: string, state: CallState, version: number): Call => ({
  id,
  state,
  version,
  type: 'audio',
  role: 'caller',
  otherUser: { id: 'u', displayName: 'Bob', picture: null },
  onThisDevice: true,
  failure: null,
  endReason: null,
  endsAt: null,
});

describe('waits', () => {
  test('grow to ten seconds, each varied a little', () => {
    const middle = [1, 2, 3, 4, 5, 6, 60].map((failures) => waitAfter(failures, () => 0.5));
    expect(middle).toEqual([1000, 2000, 4000, 8000, 10000, 10000, 10000]);
    expect([waitAfter(0, () => 0), waitAfter(0, () => 1)]).toEqual([0, 1000]);
    expect([waitAfter(3, () => 0), waitAfter(3, () => 1)].map(Math.round)).toEqual([3200, 4800]);
  });
});

test('joining gives the link, or what is true now', async () => {
  const requests: unknown[] = [];
  const answer = (status: number, body: unknown) =>
    new Api({
      fetch: (url, init) => {
        requests.push([init?.method, url, init?.body]);
        return Promise.resolve(Response.json(body, { status }));
      },
    });
  await expect(answer(200, { url: 'https://meet.test/a' }).join('1')).resolves.toEqual({
    url: 'https://meet.test/a',
    alsoElsewhere: false,
    expiresInSeconds: 900, // Without a lifetime: the 15 minutes Nexus gives.
  });
  await expect(
    answer(200, { url: 'https://meet.test/b', alsoElsewhere: true, expiresInSeconds: 600 }).join(
      '1',
      'closeOrReturn',
    ),
  ).resolves.toEqual({ url: 'https://meet.test/b', alsoElsewhere: true, expiresInSeconds: 600 });
  expect(requests.at(-1)).toEqual(['POST', '/api/v1/calls/1/join', '{"onLeave":"closeOrReturn"}']);
  await expect(
    answer(200, { url: 'https://meet.test/c', expiresInSeconds: 300 }).joinElsewhere('1'),
  ).resolves.toEqual({ url: 'https://meet.test/c', expiresInSeconds: 300 });
  expect(requests.at(-1)).toEqual(['POST', '/api/v1/calls/1/join-elsewhere', null]);
  await expect(answer(200, { url: 'https://meet.test/d' }).joinElsewhere('1')).rejects.toThrow();
  const now = {
    type: 'urn:x',
    revision: 7,
    settingsVersion: 0,
    current: null,
    call: { ...callData('1'), state: 'ended', version: 5, secondsLeft: null },
  };
  await expect(answer(409, now).join('1')).resolves.toMatchObject({
    refused: 'urn:x',
    revision: 7,
    current: null,
    call: { state: 'ended' },
  });
  await expect(answer(404, { type: 'urn:y' }).join('1')).rejects.toMatchObject({ status: 404 });
  expect(requests[0]).toEqual(['POST', '/api/v1/calls/1/join', null]);
});

test('a state of a newer server is accepted and means nothing to do, not an ended call', async () => {
  const api = new Api({
    fetch: () =>
      Promise.resolve(
        Response.json({
          revision: 3,
          settingsVersion: 0,
          current: { ...callData('1'), state: 'somethingNew' },
        }),
      ),
  });
  const { current } = await api.current();
  expect(current?.state).toBe('somethingNew');
  expect(current && isOver(current)).toBe(false);
});

describe('event text', () => {
  const bytes = new TextEncoder().encode(
    ': comment\nevent: sync\ndata: {}\n\nevent: call\r\ndata: {"a":\r\ndata: "ö"}\r\n\r\n',
  );

  test.each([1, 2, 3, 7, 1000])('is read in pieces of %i bytes', (size) => {
    const text = new EventText();
    const events = [];
    for (let at = 0; at < bytes.length; at += size) {
      events.push(...text.add(bytes.slice(at, at + size)));
    }
    expect(events).toEqual([
      { name: 'sync', data: '{}' },
      { name: 'call', data: '{"a":\n"ö"}' },
    ]);
  });
});

test('an event that grows beyond 64 KiB ends the stream, also in many small lines', () => {
  const big = new TextEncoder().encode(`event: call\ndata: ${'x'.repeat(64 * 1024)}`);
  expect(() => new EventText().add(big)).toThrow();
  const text = new EventText();
  const line = new TextEncoder().encode(`data: ${'y'.repeat(1000)}\n`);
  expect(() => {
    for (let i = 0; i < 70; i++) text.add(line);
  }).toThrow();
  // After a complete event the count starts again.
  const ok = new EventText();
  const event = new TextEncoder().encode(`event: call\ndata: ${'z'.repeat(40_000)}\n\n`);
  expect([...ok.add(event), ...ok.add(event)]).toHaveLength(2);
});

describe('answers that do not fit the contract', () => {
  const api = (status: number, body: unknown, headers: Record<string, string> = {}) =>
    new Api({
      fetch: () =>
        Promise.resolve(
          new Response(typeof body === 'string' ? body : JSON.stringify(body), { status, headers }),
        ),
    });
  const invalid = { status: 502, type: 'urn:meety-nexus:invalid-response' };

  test('are refused, and additional fields are welcome', async () => {
    await expect(api(200, { settingsVersion: 0, current: null }).current()).rejects.toMatchObject(
      invalid,
    );
    await expect(
      api(200, { revision: 1, settingsVersion: 0, current: { id: '1' } }).current(),
    ).rejects.toMatchObject(invalid);
    await expect(api(200, { user: { id: 'a' } }).me()).rejects.toMatchObject(invalid);
    await expect(api(200, { version: 1, settings: { a: 1 } }).settings()).rejects.toMatchObject(
      invalid,
    );
    await expect(api(200, '<html>').current()).rejects.toMatchObject(invalid);
    await expect(api(200, { call: { ...callData('2'), id: '2' } }).call('1')).rejects.toMatchObject(
      invalid,
    );
    await expect(
      api(200, {
        revision: 1,
        settingsVersion: 0,
        current: { ...callData('1'), extra: 1 },
        new: 2,
      }).current(),
    ).resolves.toMatchObject({ revision: 1, current: { id: '1' } });
  });

  test('a waiting time of the server is never longer than a timer can wait', async () => {
    await expect(api(503, {}, { 'Retry-After': '99999999' }).me()).rejects.toMatchObject({
      retryAfter: 2_147_483_647,
    });
  });
});

const callData = (id: string) => ({
  id,
  state: 'ringing',
  version: 1,
  secondsLeft: 20,
  type: 'audio',
  role: 'recipient',
  otherUser: { id: 'u', displayName: 'Bob', picture: null },
  onThisDevice: false,
  failure: null,
  endReason: null,
});

describe('call on the screen', () => {
  test('a late answer about an ended call does not remove the next one', () => {
    const screen = new CallOnScreen();
    screen.situation({ revision: 42, settingsVersion: 0, current: call('a', 'ringing', 2) });
    screen.situation({ revision: 44, settingsVersion: 0, current: call('b', 'connecting', 1) });
    screen.action({
      revision: 43,
      settingsVersion: 0,
      current: null,
      call: call('a', 'cancelled', 3),
      refused: null,
    });
    expect(screen.call?.id).toBe('b');
    expect(screen.unclear).toBeNull();
  });

  test('the result of the own action shows the end at once', () => {
    const screen = new CallOnScreen();
    screen.situation({ revision: 1, settingsVersion: 0, current: call('a', 'ready', 4) });
    screen.action({
      revision: 2,
      settingsVersion: 0,
      current: null,
      call: call('a', 'ended', 5),
      refused: null,
    });
    expect(screen.call?.state).toBe('ended');
    expect(screen.unclear).toBeNull();
    screen.dismiss('a');
    expect(screen.call).toBeNull();
  });

  test('a call that disappeared stays until somebody says how it ended', () => {
    const screen = new CallOnScreen();
    screen.situation({ revision: 1, settingsVersion: 0, current: call('a', 'ringing', 2) });
    screen.situation({ revision: 2, settingsVersion: 0, current: null });
    expect(screen.call?.state).toBe('ringing');
    expect(screen.unclear).toBe('a');
    screen.one(call('b', 'ended', 9)); // another call
    screen.one(call('a', 'connecting', 1)); // older
    expect(screen.call?.state).toBe('ringing');
    expect(screen.unclear).toBe('a');
    screen.one(call('a', 'missed', 3));
    expect(screen.call?.state).toBe('missed');
    expect(screen.unclear).toBeNull();
  });

  test('one call by its ID never becomes the current one', () => {
    const screen = new CallOnScreen();
    screen.one(call('a', 'ringing', 2));
    expect(screen.call).toBeNull();
  });

  test('after sync also a lower revision counts', () => {
    const screen = new CallOnScreen();
    screen.situation({ revision: 50, settingsVersion: 0, current: call('a', 'ringing', 2) });
    screen.situation({ revision: 7, settingsVersion: 0, current: null });
    expect(screen.unclear).toBeNull();
    screen.forgetRevision();
    screen.situation({ revision: 7, settingsVersion: 0, current: null });
    expect(screen.unclear).toBe('a');
  });

  test('a start that is over at once is shown, but not over a current call', () => {
    const screen = new CallOnScreen();
    screen.started({
      revision: 1,
      settingsVersion: 0,
      current: null,
      call: call('a', 'busy', 1),
      refused: null,
    });
    expect(screen.call?.state).toBe('busy');
    const incoming = call('b', 'ringing', 2);
    screen.situation({ revision: 3, settingsVersion: 0, current: incoming });
    screen.started({
      revision: 2,
      settingsVersion: 0,
      current: null,
      call: call('c', 'busy', 1),
      refused: null,
    });
    expect(screen.call).toBe(incoming);
    screen.dismiss('b'); // the current call cannot be dismissed
    expect(screen.call).toBe(incoming);
  });
});
