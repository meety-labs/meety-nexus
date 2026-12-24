import { act, fireEvent, render, screen, within } from '@testing-library/react';
import { StrictMode } from 'react';
import { Client, type CallType } from '../app';
import { call, FakeServer, ownAccount, page, past, type FakeChats } from '../test/fakeServer';
import { Api } from '../test/api';
import { fakePlatform, FakeNotifications, FakeSound } from '../test/platform';
import { App } from './App';

const bob = { id: 'u', loginName: 'bob', displayName: 'Bob', picture: null };
const signedIn = {
  device: { id: 'd', name: 'Test' },
  user: { ...bob, displayName: 'Alice', picture: null },
};
const link = 'https://meet.test/join#secret';
type Call = ReturnType<typeof call>;

let server: FakeServer;
let sound: FakeSound;
let notifications: FakeNotifications;
let visible = true;

const open = (becomesMeeting = false, history = page(1, []), soundReady = true) => {
  vi.useFakeTimers();
  server = new FakeServer();
  server.history = history;
  sound = new FakeSound();
  sound.ready = soundReady;
  notifications = new FakeNotifications();
  visible = true;
  const platform = fakePlatform({ becomesMeeting, notifications, isVisible: () => visible }, sound);
  const client = new Client(new Api({ fetch: server.fetch }), platform, () => 0.5);
  render(
    <StrictMode>
      <App client={client} />
    </StrictMode>,
  );
  server.requests.shift(); // StrictMode starts everything twice.
};
const answer = (body: unknown, status = 200) => act(() => server.answer(body, status));
const wait = (time: number) => act(() => vi.advanceTimersByTimeAsync(time));
const connect = async (
  current: Call | null = null,
  becomesMeeting = false,
  history = page(1, []),
  soundReady = true,
) => {
  open(becomesMeeting, history, soundReady);
  await answer(signedIn);
  await act(() => server.event('sync'));
  await answer({ revision: 1, current });
};
const news = async (revision: number, current: Call | null, ended?: Call) => {
  await act(() => server.event('call', { revision }));
  await answer({ revision, current });
  if (ended) {
    await answer({ call: ended });
  }
};
const press = (name: string) =>
  act(async () => {
    fireEvent.click(screen.getByRole('button', { name }));
    await vi.advanceTimersByTimeAsync(0);
  });
/** One of the pages in the rail. */
const goTo = (name: string) =>
  act(async () => {
    fireEvent.click(screen.getByRole('button', { name: new RegExp(`^${name}`) }));
    await vi.advanceTimersByTimeAsync(0);
  });
const card = () => screen.queryByRole('region', { name: /call$/ });
const buttons = () =>
  within(card() ?? document.body)
    .queryAllByRole('button')
    .map((button) => button.textContent);

afterEach(() => vi.useRealTimers());

test('signing in: a refused code, then a good one', async () => {
  open();
  expect(screen.getByText('Connecting…')).toBeInTheDocument();
  await answer({}, 401);
  expect(screen.getByLabelText('Name of this device')).toHaveValue('Chrome on Linux');
  fireEvent.change(screen.getByLabelText('Code'), { target: { value: 'ABC' } });
  await press('Sign in');
  expect(screen.getByRole('button', { name: 'Sign in' })).toBeDisabled();
  await answer({ type: 'urn:meety-nexus:code-not-valid' }, 400);
  expect(screen.getByRole('alert')).toHaveTextContent('This code is not valid. Ask for a new one.');
  await press('Sign in');
  await answer(signedIn, 201);
  expect(screen.getByTitle('Alice')).toBeInTheDocument();
  expect(screen.getByText('Not connected. You cannot be called.')).toBeInTheDocument();
});

test('finding and calling somebody, up to the meeting', async () => {
  await connect();
  expect(screen.getByText('Connected')).toBeInTheDocument();
  const field = screen.getByLabelText('Find people');
  fireEvent.change(field, { target: { value: 'b' } });
  await wait(1000);
  expect(server.requests).toHaveLength(0);
  fireEvent.change(field, { target: { value: 'bo' } });
  fireEvent.change(field, { target: { value: 'bob' } });
  await wait(1000);
  expect(server.requests).toHaveLength(1);
  await answer({ users: [bob] });
  await press('Video call to Bob');
  expect(server.requests[0]?.content).toMatchObject({ userId: 'u', type: 'video' });

  const mine = { role: 'caller', type: 'video' as CallType, onThisDevice: true } as const;
  const started = { ...call('1', 'connecting', 1), ...mine };
  await answer({ revision: 2, current: started, call: started });
  const card = within(screen.getByRole('region', { name: 'Video call' }));
  expect(card.getByRole('status')).toHaveTextContent('Connecting…');
  expect(buttons()).toEqual(['Cancel']);
  expect(server.requests).toHaveLength(0); // Only a called device reports ringing.

  await news(3, { ...call('1', 'ringing', 2), ...mine });
  expect(card.getByRole('status')).toHaveTextContent('Ringing…');
  await news(4, { ...call('1', 'provisioning', 3), ...mine });
  expect(card.getByRole('status')).toHaveTextContent('Preparing the meeting…');
  await news(5, { ...call('1', 'ready', 4), ...mine });
  await answer({ url: link });
  const meeting = card.getByRole('link', { name: 'Open meeting' });
  expect(meeting).toHaveAttribute('href', link);
  expect(meeting).toHaveAttribute('target', '_blank');
  expect(meeting).toHaveAttribute('rel', 'noopener noreferrer');
  expect(buttons()).toEqual(['Join from another device', 'End call']);
  expect(screen.queryByText('You are also in this call on another device.')).toBeNull();

  await press('End call');
  const ended = { ...call('1', 'ended', 5, null), ...mine };
  await answer({ revision: 6, current: null, call: ended });
  expect(card.getByRole('status')).toHaveTextContent('Call ended');
  expect(screen.queryByRole('link')).toBeNull();
  await press('Close');
  expect(screen.queryByRole('region', { name: 'Video call' })).toBeNull();
});

test('being called: shown first, then reported', async () => {
  await connect(call('1', 'connecting', 1));
  expect(screen.getByRole('heading', { name: 'Bob' })).toBeInTheDocument();
  expect(document.title).toBe('Bob is calling');
  expect(buttons()).toEqual(['Accept', 'Decline', 'Mute']);
  const ringing = call('1', 'ringing', 2);
  const report = server.requests.at(-1)?.path;
  expect(report).toBe('/calls/1/ringing');
  server.requests.splice(0, server.requests.length - 1);
  await answer({ revision: 2, current: ringing, call: ringing });
  expect(screen.getByText('Incoming call')).toBeInTheDocument();

  await press('Accept');
  expect(server.requests[0]?.path).toBe('/calls/1/accept');
  // Another device was faster.
  const elsewhere = call('1', 'provisioning', 3);
  await answer({ type: 'urn:x', revision: 3, current: elsewhere, call: elsewhere }, 409);
  expect(screen.getByText('On another device')).toBeInTheDocument();
  expect(buttons()).toEqual(['End call']);
  expect(document.title).toBe('Meety Nexus');
});

test('the page that becomes the meeting asks and reports nothing', async () => {
  await connect(call('1', 'ringing', 2), true);
  expect(screen.getByText('Starting the call…')).toBeInTheDocument();
  expect(document.title).toBe('Meety Nexus');
  expect(buttons()).toEqual([]);
  expect(screen.queryByLabelText('Find people')).toBeNull();
  expect(server.requests).toHaveLength(0);
  await news(2, { ...call('1', 'provisioning', 3), onThisDevice: true });
  expect(screen.getByText('Preparing the meeting…')).toBeInTheDocument();
});

test('a meeting on another device is offered here only on request, and says so', async () => {
  await connect(call('1', 'ready', 4));
  expect(screen.getByText('On another device')).toBeInTheDocument();
  expect(screen.queryByText('Getting the link…')).toBeNull();
  expect(buttons()).toEqual(['Join here', 'Join from another device', 'End call']);

  await press('Join here');
  expect(server.requests.at(-1)?.path).toBe('/calls/1/join');
  await answer({ url: 'https://meet.test/join#x', alsoElsewhere: true });
  expect(screen.getByRole('link', { name: 'Open meeting' })).toHaveAttribute(
    'href',
    'https://meet.test/join#x',
  );
  expect(screen.getByText('You are also in this call on another device.')).toBeInTheDocument();
  expect(buttons()).toEqual(['Join from another device', 'End call']);
});

test('a personal link for another device is shown on request, until it expires', async () => {
  await connect(call('1', 'ready', 4));
  await press('Join from another device');
  expect(server.requests.at(-1)?.path).toBe('/calls/1/join-elsewhere');
  await answer({ url: 'https://meet.test/join#personal', expiresInSeconds: 300 });
  expect(screen.getByRole('img', { name: 'QR code of the link' })).toBeInTheDocument();
  expect(
    screen.getByText('Anyone with this link can join as you for 5 minutes.'),
  ).toBeInTheDocument();
  await wait(300_000);
  expect(screen.queryByRole('img', { name: 'QR code of the link' })).toBeNull();
});

test('without a connection an incoming call goes after its time, and returns only as what it was', async () => {
  await connect(call('1', 'ringing', 2, 45));
  server.refuseStreams = () => new Response('{}', { status: 502 });
  await wait(44_999);
  expect(screen.getByText('Not connected. You cannot be called.')).toBeInTheDocument();
  expect(buttons()).toEqual(['Accept', 'Decline', 'Mute']); // It may still arrive.
  await wait(1);
  expect(screen.getByText('No connection')).toBeInTheDocument();
  expect(buttons()).toEqual([]);
  expect(document.title).toBe('Meety Nexus');

  server.refuseStreams = null;
  const before = server.streams.length;
  while (server.streams.length === before) {
    await wait(1000);
  }
  await act(() => server.event('sync'));
  await answer({ revision: 3, current: null });
  await answer({ call: call('1', 'missed', 3, null) });
  expect(screen.getByText('Missed call')).toBeInTheDocument();
  expect(screen.getByText('Connected')).toBeInTheDocument();
  expect(buttons()).toEqual(['Call back', 'Close']);
});

test('nobody can be called without a connection', async () => {
  open();
  await answer(signedIn);
  fireEvent.change(screen.getByLabelText('Find people'), { target: { value: 'bob' } });
  await wait(1000);
  await answer({ users: [bob] });
  expect(screen.getByRole('button', { name: 'Audio call to Bob' })).toBeDisabled();
});

test('an action that does not arrive can be tried again', async () => {
  await connect(call('1', 'ringing', 2));
  await press('Decline');
  act(() => server.requests.shift()?.fail());
  await wait(0);
  expect(within(card() ?? document.body).getByRole('alert')).toHaveTextContent(
    'Nexus cannot be reached. Try again.',
  );
  expect(screen.getByRole('button', { name: 'Decline' })).toBeEnabled();
});

const caller = { role: 'caller' } as const;
const full = { ...caller, failure: 'noFreeMeeting' } as const;
const away = { ...caller, failure: 'unavailable' } as const;
test.each([
  ['busy', caller, 'Bob is in a call', 'Call again'],
  ['unavailable', caller, 'Bob cannot be reached', 'Call again'],
  ['missed', caller, 'No answer', 'Call again'],
  ['missed', {}, 'Missed call', 'Call back'],
  ['unavailable', {}, 'Missed call', 'Call back'],
  ['declined', caller, 'Declined', 'Call again'],
  ['declined', {}, 'Declined', 'Call back'],
  ['cancelled', {}, 'Cancelled', 'Call back'],
  ['ended', {}, 'Call ended', 'Call again'],
  ['ended', { endReason: 'absent' }, 'Call ended: one of you was away', 'Call again'],
  ['ended', { endReason: 'timeLimit' }, 'Call ended: time is up', 'Call again'],
  ['failed', full, 'No free meeting. Try again later.', 'Call again'],
  ['failed', away, 'The meeting could not be created', 'Call again'],
] as const)('a call that is %s %o: %s, %s', async (state, details, text, again) => {
  await connect({ ...call('1', 'ringing', 2), ...details, failure: null });
  await news(2, null, { ...call('1', state, 3, null), ...details });
  expect(
    within(screen.getByRole('region', { name: /call$/ })).getByRole('status'),
  ).toHaveTextContent(text);
  expect(buttons()).toEqual([again, 'Close']);
  expect(screen.getByLabelText('Find people')).toBeInTheDocument();
});

test('calling again: the same person and type, and the reason if it does not work', async () => {
  const video = { type: 'video' as CallType };
  await connect({ ...call('1', 'ringing', 2), ...video });
  await news(2, null, { ...call('1', 'missed', 3, null), ...video });
  await press('Call back');
  expect(server.requests[0]?.content).toMatchObject({ userId: 'u', type: 'video' });
  expect(screen.getByRole('button', { name: 'Call back' })).toBeDisabled();
  await answer({ type: 'urn:meety-nexus:user-not-found' }, 404);
  expect(
    within(screen.getByRole('region', { name: /call$/ })).getByRole('alert'),
  ).toHaveTextContent('This person is no longer here.');

  await press('Call back');
  const started = { ...call('2', 'connecting', 1), ...video, role: 'caller' as const };
  await answer({ revision: 3, current: started, call: started });
  expect(buttons()).toEqual(['Cancel']);

  await news(4, null, { ...started, state: 'missed', version: 2 });
  await act(() => vi.advanceTimersByTimeAsync(20_000)); // The stream is silent: not connected.
  expect(screen.getByRole('button', { name: 'Call again' })).toBeDisabled();
});

test('the history: who, what and when, and calling back from it', async () => {
  const mine = { role: 'caller', missed: false } as const;
  await connect(
    null,
    false,
    page(1, [
      past('1', true, { type: 'video' }),
      past('2', false, { ...mine, state: 'busy' }),
      past('3', false, { missed: false, state: 'declined' }),
      past('4', false, { missed: false, state: 'cancelled', canCall: false }),
      past('5', false, { ...mine, state: 'ended', otherUser: null, canCall: false }),
    ]),
  );
  await goTo('History');
  const list = within(screen.getByRole('region', { name: 'Call history' }));
  const times = list.getAllByRole('time').map((time) => time.textContent);
  const rows = list.getAllByRole('listitem').map((row) => row.textContent);
  expect(rows.map((row, index) => row.replace(times[index] ?? '', 'TIME'))).toEqual([
    'Bob NewMissed · Video · TIME',
    'Bob Busy · Audio · TIME',
    'Bob You declined · Audio · TIME',
    'Bob Cancelled · Audio · TIME', // Cannot be called.
    'Removed user Outgoing · Audio · TIME',
  ]);
  expect(list.getAllByRole('time')[0]).toHaveAttribute('datetime', '2026-12-10T08:30:00Z');

  // Both kinds, whatever the call was: the first one was a video call.
  expect(list.getAllByRole('button', { name: 'Video call to Bob' })).toHaveLength(3);
  const first = within(list.getAllByRole('listitem')[0] ?? document.body);
  await act(async () => {
    fireEvent.click(first.getByRole('button', { name: 'Audio call to Bob' }));
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(server.requests[0]?.content).toMatchObject({ userId: 'u', type: 'audio' });
  await answer({ type: 'urn:meety-nexus:user-not-found' }, 404);
  expect(list.getByRole('alert')).toHaveTextContent('This person is no longer here.');
});

test('the title counts missed calls that nobody has seen', async () => {
  await connect(null, false, page(1, [past('1', true)], { newMissed: 2 }));
  expect(document.title).toBe('(2) Meety Nexus');
  expect(screen.getByRole('button', { name: 'History, 2 missed' })).toBeInTheDocument();
  expect(server.requests).toHaveLength(0); // Seen only where the history is shown.
  await goTo('History');
  await answer({ revision: 2, current: null, call: null });
  expect(document.title).toBe('Meety Nexus');
});

test('only missed calls, and older ones', async () => {
  await connect(null, false, page(1, [past('1')], { more: true }));
  server.history = page(1, []);
  await goTo('History');
  await press('Show older');
  expect(screen.queryByRole('button', { name: 'Show older' })).toBeNull();
  await press('Missed');
  expect(screen.getByRole('button', { name: 'Missed' })).toHaveAttribute('aria-pressed', 'true');
  expect(screen.getByText('No missed calls')).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Clear history' })).toBeNull();
});

test('clearing the history asks first, and asks again if a call has come meanwhile', async () => {
  await connect(null, false, page(1, [past('1')]));
  await goTo('History');
  await press('Clear history');
  await press('Keep');
  await press('Clear history');
  expect(server.requests).toHaveLength(0);
  server.history = page(2, [past('2'), past('1')]);
  await news(2, null);
  expect(screen.queryByRole('button', { name: 'Clear' })).toBeNull();

  await press('Clear history');
  await press('Clear');
  expect(server.requests[0]?.path).toBe('/calls?revision=2');
  server.history = page(3, []);
  await answer({ revision: 3, current: null, call: null });
  expect(screen.getByText('No calls yet')).toBeInTheDocument();
});

test('an incoming call can be muted, and still be answered', async () => {
  await connect(call('1', 'ringing', 2));
  expect(sound.playing).toEqual(['classic']);
  expect(buttons()).toEqual(['Accept', 'Decline', 'Mute']);
  await press('Mute');
  expect(sound.playing).toEqual([]);
  expect(buttons()).toEqual(['Accept', 'Decline']);
});

test('choosing how calls ring', async () => {
  await connect();
  await goTo('Settings');
  const version = { product: 'Meety Nexus', version: '0.4.1', commit: 'abc' };
  for (const request of ['dropped by StrictMode', 'shown']) {
    expect(await answer(version), request).toBe('/version');
  }
  await wait(0);
  expect(screen.getByText('0.4.1')).toBeInTheDocument();
  const tone = screen.getByRole('combobox', { name: 'Tone' });
  fireEvent.change(tone, { target: { value: 'soft' } });
  await wait(0);
  expect(sound.once).toEqual(['soft']);
  expect(server.requests[0]?.content).toEqual({ settings: { 'web.ringtone': 'soft' } });
  server.settings = { version: 1, settings: { 'web.ringtone': 'soft' } };
  await answer(server.settings);
  expect(tone).toHaveValue('soft');

  fireEvent.click(screen.getByRole('switch', { name: 'Sound for incoming calls' }));
  await wait(0);
  expect(tone).toBeDisabled();
  await answer({}, 503);
  expect(tone).toBeEnabled();
  expect(screen.getByLabelText('Sound for incoming calls')).toBeChecked();
  expect(
    within(screen.getByRole('region', { name: 'Ringing' })).getByRole('alert'),
  ).toHaveTextContent('Nexus cannot be reached. Try again.');
});

test('text and display size stay in this browser and keep the page as it is', async () => {
  await connect();
  await goTo('Settings');
  const select = (name: string, value: string) =>
    act(() => fireEvent.change(screen.getByRole('combobox', { name }), { target: { value } }));
  const scope = () => screen.getByRole('banner').closest('.mn-zoom, .mn-zoom-off');
  expect(scope()).toHaveClass('mn-zoom-off');

  await select('Display size', 'larger');
  expect(scope()).toHaveClass('mn-zoom');
  expect((scope() as HTMLElement).style.zoom).toBe('1.3');
  // Still the same page: nothing was mounted again.
  expect(screen.getByRole('combobox', { name: 'Display size' })).toHaveValue('larger');
  await select('Text size', 'large');
  expect(document.documentElement.style.getPropertyValue('--mn-font-scale')).toBe('1.15');
  expect(localStorage.getItem('nexus.displaysize')).toBe('larger');
  expect(localStorage.getItem('nexus.textsize')).toBe('large');
  expect(server.requests.map(({ path }) => path)).not.toContain('/settings');

  await select('Display size', 'default');
  await select('Text size', 'default');
  expect(scope()).toHaveClass('mn-zoom-off');
  expect(document.documentElement.style.getPropertyValue('--mn-font-scale')).toBe('');
  expect(localStorage.getItem('nexus.textsize')).toBeNull();
});

test('the text of messages has a size of its own, where there are messages', async () => {
  await withChats();
  await goTo('Settings');
  const size = () => screen.getByRole('combobox', { name: 'Message text size' });
  await act(() => fireEvent.change(size(), { target: { value: 'larger' } }));
  expect(document.documentElement.style.getPropertyValue('--mn-message-scale')).toBe('1.4');
  expect(localStorage.getItem('nexus.messagesize')).toBe('larger');
  await act(() => fireEvent.change(size(), { target: { value: 'default' } }));
  expect(document.documentElement.style.getPropertyValue('--mn-message-scale')).toBe('');
  expect(localStorage.getItem('nexus.messagesize')).toBeNull();
});

test('turning on notifications', async () => {
  await connect();
  await goTo('Settings');
  await press('Turn on notifications');
  expect(screen.getByText('Notifications are on in this browser.')).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Turn on notifications' })).toBeNull();
});

test('asks for a click while the browser allows no sound', async () => {
  await connect(call('1', 'ringing', 2), false, page(1, []), false);
  expect(sound.playing).toEqual([]);
  expect(buttons()).toEqual(['Accept', 'Decline']); // Nothing to mute.
  await press('Turn on sound');
  expect(sound.playing).toEqual(['classic']);
  expect(buttons()).toEqual(['Accept', 'Decline', 'Mute']);
  expect(screen.queryByRole('button', { name: 'Turn on sound' })).toBeNull();
});

test('does not ask for a click to somebody who wants no sound', async () => {
  open(false, page(1, []), false);
  server.settings = { version: 1, settings: { 'ring.sound': 'off' } };
  await answer(signedIn);
  await act(() => server.event('sync'));
  await answer({ revision: 1, current: call('1', 'ringing', 2) });
  expect(buttons()).toEqual(['Accept', 'Decline']);
  expect(screen.queryByRole('button', { name: 'Turn on sound' })).toBeNull();
});

test('the page that becomes the meeting does not ask for sound', async () => {
  await connect(null, true, page(1, []), false);
  expect(screen.getByText('Starting the call…')).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Turn on sound' })).toBeNull();
});

test('people are marked to find them again, and called from the list', async () => {
  open();
  server.contacts = [
    { ...bob, id: 'b', displayName: 'Bob', picture: null, canCall: true },
    { id: 'c', loginName: 'carol', displayName: 'Carol', picture: null, canCall: false },
  ];
  await answer(signedIn);
  await act(() => server.event('sync'));
  await answer({ revision: 1, current: null });
  expect(screen.getByRole('button', { name: 'Audio call to Bob' })).toBeEnabled();
  expect(screen.queryByRole('button', { name: 'Audio call to Carol' })).toBeNull(); // Disabled.

  await press('Bob');
  await press('Bob in my list');
  server.contacts = [];
  await answer(null, 204);
  await news(2, null);
  expect(screen.getByText('Find people and save them with the star.')).toBeInTheDocument();

  fireEvent.change(screen.getByLabelText('Find people'), { target: { value: 'bob' } });
  await wait(1000);
  await answer({ users: [{ ...bob, id: 'b' }] });
  await press('Bob');
  const star = screen.getByRole('button', { name: 'Bob in my list' });
  expect(star).toHaveAttribute('aria-pressed', 'false');
  await press('Bob in my list');
  expect(server.requests[0]?.path).toBe('/directory/b');
  server.contacts = [{ ...bob, id: 'b', canCall: true }];
  await answer(null, 204);
  await news(3, null);
  expect(star).toHaveAttribute('aria-pressed', 'true');
});

test('after signing out, the next account starts afresh', async () => {
  open();
  server.contacts = [{ ...bob, id: 'b', canCall: true }];
  await answer(signedIn);
  await act(() => server.event('sync'));
  await answer({ revision: 1, current: null });
  await press('Bob');
  const details = () => screen.getByRole('complementary', { name: 'Contact details' });
  expect(within(details()).getByRole('heading', { name: 'Bob' })).toBeInTheDocument();

  await goTo('Devices');
  const laptop = {
    ...{ id: 'd', name: 'Laptop', enrolledAt: '2026-12-10T08:30:00Z' },
    ...{ lastContactAt: '2026-12-10T09:30:00Z', connected: true, current: true },
  };
  await answer({ devices: [laptop] });
  await answer({ devices: [laptop] }); // StrictMode asks twice.
  await press('Sign out');
  await act(async () => {
    fireEvent.click(
      within(screen.getByRole('group', { name: 'Sign out' })).getByRole('button', {
        name: 'Sign out',
      }),
    );
    await vi.advanceTimersByTimeAsync(0);
  });
  await answer(null, 204);

  fireEvent.change(screen.getByLabelText('Code'), { target: { value: 'NEXT' } });
  await press('Sign in');
  server.contacts = [];
  const carol = { id: 'c', loginName: 'carol', displayName: 'Carol', picture: null };
  server.account = ownAccount({ user: carol });
  await answer({ device: { id: 'd2', name: 'Test' }, user: carol }, 201);
  await act(() => server.event('sync'));
  await answer({ revision: 1, current: null });
  expect(screen.getByRole('button', { name: 'Contacts' })).toHaveAttribute('aria-current', 'page');
  expect(within(details()).queryByRole('heading', { name: 'Bob' })).toBeNull();
  expect(within(details()).getByText('Choose a person to call.')).toBeInTheDocument();
  expect(screen.getByTitle('Carol')).toBeInTheDocument();
});

test('one call at a time from the contacts, also with a double click', async () => {
  open();
  server.contacts = [{ ...bob, id: 'b', canCall: true }];
  await answer(signedIn);
  await act(() => server.event('sync'));
  await answer({ revision: 1, current: null });
  await press('Bob');
  await act(async () => {
    fireEvent.click(screen.getByRole('button', { name: 'Audio call to Bob' }));
    fireEvent.click(screen.getByRole('button', { name: 'Audio call to Bob' }));
    fireEvent.click(screen.getByRole('button', { name: 'Video call' }));
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(server.requests.filter(({ path }) => path === '/calls')).toHaveLength(1);
  expect(screen.getByRole('button', { name: 'Video call' })).toBeDisabled();
});

test('a call keeps its waiting action and its problem when it moves to the corner', async () => {
  await connect(call('1', 'ringing', 2));
  expect(card()?.className).not.toContain('floating'); // In the details of the caller.
  await press('Decline');
  expect(screen.getByRole('button', { name: 'Decline' })).toBeDisabled();
  await goTo('History');
  expect(card()?.className).toContain('floating');
  expect(screen.getByRole('button', { name: 'Decline' })).toBeDisabled(); // Still waiting.
  act(() => server.requests.find(({ path }) => path === '/calls/1/decline')?.fail());
  await wait(0);
  expect(within(card() ?? document.body).getByRole('alert')).toHaveTextContent(
    'Nexus cannot be reached. Try again.',
  );
  await goTo('Contacts');
  expect(card()?.className).not.toContain('floating');
  expect(within(card() ?? document.body).getByRole('alert')).toHaveTextContent(
    'Nexus cannot be reached. Try again.',
  );
  expect(screen.getByRole('button', { name: 'Decline' })).toBeEnabled();
});

test('a contact who is connected is shown so, with their picture', async () => {
  open();
  server.contacts = [
    { ...bob, id: 'b', picture: 'v1', canCall: true },
    { id: 'c', loginName: 'carol', displayName: 'Carol', picture: null, canCall: true },
  ];
  server.online = ['b'];
  await answer(signedIn);
  await act(() => server.event('sync'));
  await answer({ revision: 1, current: null });
  const row = (name: string) => screen.getByRole('button', { name });
  expect(row('Bob')).toHaveTextContent('@bob · Connected');
  expect(row('Bob').querySelector('img')).toHaveAttribute('src', '/api/v1/users/b/picture/v1');
  expect(row('Carol')).not.toHaveTextContent('Connected');
  server.online = [];
  await act(() => server.event('presence'));
  expect(row('Bob')).not.toHaveTextContent('Connected');
});

test('a new meeting: its link is shown until it is closed', async () => {
  await connect();
  await press('New meeting');
  expect(server.requests[0]?.path).toBe('/meetings');
  await answer({ type: 'urn:meety-nexus:no-free-meeting' }, 503);
  expect(screen.getByText('No free meeting. Try again later.')).toBeInTheDocument();
  await press('New meeting');
  await answer({ url: link }, 201);
  expect(screen.getByRole('link', { name: 'Open' })).toHaveAttribute('href', link);
  await press('Copy link');
  expect(screen.getByRole('button', { name: 'Copied' })).toBeInTheDocument();
  await press('Close');
  expect(screen.queryByRole('link')).toBeNull();
});

test('a planned meeting: mailed to the user and others, with its times', async () => {
  open();
  server.account = ownAccount({
    email: 'alice@example.com',
    features: {
      email: true,
      gravatar: true,
      presence: true,
      meetings: true,
      invitations: true,
      messages: false,
      attachments: null,
    },
  });
  await answer(signedIn);
  await act(() => server.event('sync'));
  await answer({ revision: 1, current: null });
  await press('Plan');
  fireEvent.change(screen.getByLabelText('Day'), { target: { value: '2027-01-14' } });
  fireEvent.change(screen.getByLabelText('From'), { target: { value: '23:30' } });
  fireEvent.change(screen.getByLabelText('To'), { target: { value: '00:30' } });
  fireEvent.click(screen.getByLabelText('Mail me the link'));
  fireEvent.change(screen.getByLabelText('Invite by e-mail'), {
    target: { value: 'bob@example.com; carol@example.com' },
  });
  await press('Plan');
  // The server may still create and mail it: the form stays until the answer.
  expect(screen.getByRole('button', { name: 'Cancel' })).toBeDisabled();
  const { content } = server.requests[0] ?? {};
  expect(content).toMatchObject({ mailMe: true, invite: ['bob@example.com', 'carol@example.com'] });
  const { startsAt, endsAt } = content as { startsAt: string; endsAt: string };
  expect(startsAt).toMatch(/^2027-01-14T23:30:00[+-]\d\d:\d\d$/);
  expect(Date.parse(endsAt) - Date.parse(startsAt)).toBe(3_600_000);
  await answer({ type: 'urn:meety-nexus:invalid-meeting' }, 400);
  expect(screen.getByText('At most 12 hours, 90 days ahead and 10 addresses.')).toBeInTheDocument();
  await press('Plan');
  // A refused plan keeps what was typed.
  expect(server.requests[0]?.content).toEqual(content);
  await answer(
    { url: link, startsAt, endsAt, mailedTo: ['alice@example.com', 'bob@example.com'] },
    201,
  );
  expect(screen.getByText(/^Planned: /)).toBeInTheDocument();
  expect(
    screen.getByText('Mail queued for alice@example.com, bob@example.com.'),
  ).toBeInTheDocument();
  expect(screen.getByRole('link', { name: 'Open' })).toHaveAttribute('href', link);
  await press('Close');
  // The next meeting starts without the guests of the last one.
  await press('Plan');
  expect(screen.getByLabelText('Invite by e-mail')).toHaveValue('');
  expect(screen.getByLabelText('Mail me the link')).not.toBeChecked();
  fireEvent.change(screen.getByLabelText('Invite by e-mail'), {
    target: { value: 'dan@example.com' },
  });
  await press('Cancel');
  await press('Plan');
  expect(screen.getByLabelText('Invite by e-mail')).toHaveValue('');
  await press('Plan');
  expect(server.requests[0]?.content).toMatchObject({ mailMe: false });
  expect(server.requests[0]?.content).not.toHaveProperty('invite');
});

test('a time that the clock skips cannot be planned', async () => {
  const env = (globalThis as unknown as { process: { env: Record<string, string | undefined> } })
    .process.env;
  const zone = env.TZ;
  env.TZ = 'Europe/Stockholm';
  try {
    await connect();
    await press('Plan');
    fireEvent.change(screen.getByLabelText('Day'), { target: { value: '2027-03-28' } });
    fireEvent.change(screen.getByLabelText('From'), { target: { value: '02:30' } });
    fireEvent.change(screen.getByLabelText('To'), { target: { value: '04:00' } });
    expect(screen.getByText(/02:30 does not exist that day/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Plan' })).toBeDisabled();
    fireEvent.change(screen.getByLabelText('From'), { target: { value: '23:00' } });
    expect(screen.getByText('Ends the next day.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Plan' })).toBeEnabled();
  } finally {
    env.TZ = zone;
  }
});

test('the plan opens at the next full hour, and keeps a draft that still lies ahead', async () => {
  await connect();
  const before = new Date();
  await press('Plan');
  const day = () => (screen.getByLabelText('Day') as HTMLInputElement).value;
  const from = () => (screen.getByLabelText('From') as HTMLInputElement).value;
  expect(from()).toMatch(/^\d\d:00$/);
  expect(new Date(`${day()}T${from()}`) > before).toBe(true);
  fireEvent.change(screen.getByLabelText('Day'), { target: { value: '2099-05-04' } });
  await press('Cancel');
  await press('Plan');
  expect(day()).toBe('2099-05-04');
  fireEvent.change(screen.getByLabelText('Day'), { target: { value: '2000-05-04' } });
  await press('Cancel');
  await press('Plan');
  expect(new Date(`${day()}T${from()}`) > before).toBe(true);
});

test('planning without mail where the server or the account has none', async () => {
  await connect();
  await press('Plan');
  expect(screen.queryByLabelText('Mail me the link')).toBeNull();
  expect(screen.queryByLabelText('Invite by e-mail')).toBeNull();
  await press('Cancel');
  expect(screen.getByRole('button', { name: 'New meeting' })).toBeInTheDocument();
});

test('what the server does not offer is not shown', async () => {
  open();
  server.account = null; // Before 0.4.4.
  await answer(signedIn);
  await act(() => server.event('sync'));
  await answer({ revision: 1, current: null });
  expect(screen.queryByRole('button', { name: 'New meeting' })).toBeNull();
  expect(screen.queryByRole('button', { name: 'Plan' })).toBeNull();
  await goTo('Settings');
  expect(screen.queryByText('Account')).toBeNull();
  expect(screen.getByText('Theme')).toBeInTheDocument();
});

test('an e-mail address is confirmed with the code, and others can be kept from seeing', async () => {
  await connect();
  await goTo('Settings');
  server.requests = []; // The version, which this test does not need.
  await press('Add e-mail');
  fireEvent.change(screen.getByLabelText('E-mail address'), {
    target: { value: 'alice@example.com' },
  });
  await press('Send code');
  expect(server.requests[0]).toMatchObject({
    path: '/account/email',
    content: { address: 'alice@example.com' },
  });
  server.account = ownAccount({ emailToConfirm: 'alice@example.com' });
  await answer(null, 202);
  await news(2, null);
  expect(screen.getByText('A code is on its way to alice@example.com.')).toBeInTheDocument();
  fireEvent.change(screen.getByLabelText('Code'), { target: { value: 'ABCD-EFGH' } });
  await press('Confirm');
  await answer({ type: 'urn:meety-nexus:email-taken' }, 409);
  expect(screen.getByText('Another user has this address.')).toBeInTheDocument();
  await press('Confirm');
  server.account = ownAccount({ email: 'alice@example.com' });
  await answer(null, 204);
  await news(3, null);
  expect(screen.getByRole('button', { name: 'Change e-mail' })).toBeInTheDocument();
  expect(screen.queryByLabelText('Code')).toBeNull();
  expect(screen.getByRole('button', { name: 'Use Gravatar' })).toBeInTheDocument();

  fireEvent.click(screen.getByLabelText('Show when I am connected'));
  expect(server.requests[0]).toMatchObject({ path: '/account', content: { showsPresence: false } });
});

test('the location in photos is removed where the server can send files', async () => {
  open();
  const account = ownAccount();
  server.account = ownAccount({
    features: {
      ...account.features,
      attachments: { maxFileBytes: 1000, maxPerMessage: 10, quotaBytes: 10_000 },
    },
  });
  await answer(signedIn);
  await act(() => server.event('sync'));
  await answer({ revision: 1, current: null });
  await goTo('Settings');
  server.requests = [];
  fireEvent.click(screen.getByLabelText('Remove location from photos'));
  expect(server.requests.at(-1)).toMatchObject({
    path: '/account',
    content: { removesPhotoLocation: false },
  });
});

test('a code to sign in by e-mail, where the server offers it', async () => {
  open();
  server.byEmail = true;
  await answer({}, 401);
  fireEvent.change(screen.getByLabelText('E-mail address'), {
    target: { value: 'alice@example.com' },
  });
  await press('Send code');
  expect(server.requests[0]).toMatchObject({
    path: '/sign-in/email',
    content: { address: 'alice@example.com' },
  });
  await answer(null, 202);
  expect(screen.getByText(/^If alice@example.com belongs to an account/)).toBeInTheDocument();
});

const carol = { id: 'c', loginName: 'carol', displayName: 'Carol', picture: null };

/** Signed in where the server offers messages, with one conversation with Carol. */
const withChats = async (unread = 0, files = false) => {
  open();
  const me = signedIn.user;
  server.account = ownAccount({
    user: me,
    features: {
      email: true,
      gravatar: true,
      presence: true,
      meetings: true,
      invitations: false,
      messages: true,
      attachments: files ? { maxFileBytes: 1000, maxPerMessage: 3, quotaBytes: 10_000 } : null,
    },
  });
  server.contacts = [{ ...carol, canCall: true }];
  const message = {
    id: 'm1',
    sequence: 1,
    author: carol,
    kind: 'text',
    text: 'Lunch?',
    createdAt: '2026-12-21T10:00:00Z',
    editedAt: null,
    deletedAt: null,
    changedIn: 1,
    contentRevision: 1,
    threadId: null,
    replies: 0,
    lastReplyAt: null,
    reactions: [],
  };
  const chats: FakeChats = {
    list: [
      {
        id: 'k',
        kind: 'direct',
        name: null,
        others: [carol],
        members: 2,
        role: 'member',
        last: message,
        unread,
        readUpTo: 0,
        version: 1,
        activeAt: '2026-12-21T10:00:00Z',
      },
    ],
    details: [
      {
        id: 'k',
        kind: 'direct',
        name: null,
        history: 'all',
        role: 'member',
        members: [
          { user: me, role: 'member', joinedAt: '2026-12-21T09:00:00Z' },
          { user: carol, role: 'member', joinedAt: '2026-12-21T09:00:00Z' },
        ],
        visibleAfter: 0,
        readUpTo: 0,
        lastSequence: 1,
        version: 1,
        createdAt: '2026-12-21T09:00:00Z',
      },
    ],
    messages: { k: [message] },
    changes: [],
    version: 1,
  };
  server.chats = chats;
  await answer(signedIn);
  await act(() => server.event('sync'));
  await answer({ revision: 1, current: null });
  return chats;
};

test('messages: unread ones are counted, read when shown, and answered', async () => {
  const chats = await withChats(1);
  expect(screen.getByRole('button', { name: 'Messages, 1 unread' })).toBeInTheDocument();
  expect(document.title).toBe('(1) Meety Nexus');
  await goTo('Messages');
  await press('Carol, 1 unread');
  const chat = screen.getByRole('region', { name: 'Carol' });
  expect(within(chat).getByText('Lunch?')).toBeInTheDocument();
  expect(chats.changes).toContain('PUT /conversations/k/read');
  expect(screen.queryByRole('button', { name: /unread/ })).toBeNull();

  const field = screen.getByLabelText('New message');
  fireEvent.change(field, { target: { value: 'Yes, at 12.' } });
  await act(async () => {
    fireEvent.keyDown(field, { key: 'Enter' });
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(field).toHaveValue('');
  expect(within(chat).getByText('Yes, at 12.')).toBeInTheDocument();
  expect(chats.changes).toContain('POST /conversations/k/messages');
  expect(screen.queryByText('Sending…')).toBeNull();
});

test('messages: from a contact to the conversation with them', async () => {
  await withChats();
  await press('Carol');
  await press('Message');
  const chat = screen.getByRole('region', { name: 'Carol' });
  expect(within(chat).getByText('Lunch?')).toBeInTheDocument();
});

test('messages: either of two clears the history for themselves, or deletes it for both', async () => {
  const chats = await withChats();
  await goTo('Messages');
  await press('Carol');
  await press('Conversation details');
  await press('Clear history');
  expect(
    screen.getByText('The messages disappear for you, not for the others.'),
  ).toBeInTheDocument();
  await press('Clear history');
  expect(chats.changes).toContain('PUT /conversations/k/cleared');
  await press('Back to the conversation');
  await wait(0);
  const chat = screen.getByRole('region', { name: 'Carol' });
  expect(within(chat).queryByText('Lunch?')).toBeNull();

  await press('Conversation details');
  await press('Delete conversation');
  expect(
    screen.getByText('The conversation and its messages are deleted for both of you.'),
  ).toBeInTheDocument();
  await press('Delete');
  expect(chats.changes).toContain('DELETE /conversations/k');
  await wait(0);
  expect(screen.getByText('No conversations yet.')).toBeInTheDocument();
});

test('messages are not offered where the server has none', async () => {
  await connect();
  expect(screen.queryByRole('button', { name: /^Messages/ })).toBeNull();
});

test('messages: a thread opens beside the conversation and takes replies', async () => {
  const chats = await withChats();
  await goTo('Messages');
  await press('Carol');
  await press('Reply in thread');
  const thread = screen.getByRole('region', { name: 'Thread' });
  expect(within(thread).getByText('Lunch?')).toBeInTheDocument();

  const field = within(thread).getByLabelText('Reply');
  fireEvent.change(field, { target: { value: 'Where?' } });
  await act(async () => {
    fireEvent.keyDown(field, { key: 'Enter' });
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(within(thread).getByText('Where?')).toBeInTheDocument();
  const sent = chats.messages.k?.at(-1);
  expect(sent?.threadId).toBe('m1');

  // The conversation shows the reply only as a count under its message.
  await act(() => server.event('conversations'));
  await wait(0);
  const chat = screen.getByRole('region', { name: 'Carol' });
  expect(within(chat).queryByText('Where?')).toBeNull();
  expect(within(chat).getByText('1 reply')).toBeInTheDocument();

  await press('Close thread');
  expect(screen.queryByRole('region', { name: 'Thread' })).toBeNull();
});

test('messages: who is typing is shown for a while', async () => {
  const chats = await withChats();
  await goTo('Messages');
  await press('Carol');
  await act(() => server.event('typing', { conversation: 'k', user: carol.id, thread: null }));
  expect(screen.getByText('Carol is typing…')).toBeInTheDocument();
  await wait(7000);
  expect(screen.queryByText('Carol is typing…')).toBeNull();

  // Whoever writes has stopped typing, also when the notice comes just after the message.
  const typing = { conversation: 'k', user: carol.id, thread: null };
  await act(() => server.event('typing', typing));
  const [first] = chats.messages.k ?? [];
  if (!first) throw new Error('A message is needed.');
  chats.version++;
  chats.messages.k?.push({
    ...first,
    id: 'm2',
    sequence: 2,
    text: 'At 12?',
    changedIn: chats.version,
  });
  await act(() => server.event('conversations'));
  await wait(0);
  expect(screen.getByText('At 12?')).toBeInTheDocument();
  expect(screen.queryByText('Carol is typing…')).toBeNull();
  await act(() => server.event('typing', typing));
  expect(screen.queryByText('Carol is typing…')).toBeNull();
});

test('messages: a new one from somebody else sounds, unless turned off', async () => {
  const chats = await withChats();
  const [summary] = chats.list;
  const next = (sequence: number) => {
    if (!summary?.last) throw new Error('A message is needed.');
    summary.last = { ...summary.last, id: `m${sequence}`, sequence, changedIn: sequence };
    summary.version = sequence;
  };
  next(2);
  await act(() => server.event('conversations'));
  await wait(0);
  expect(sound.once).toEqual(['pop']);

  await goTo('Settings');
  await answer({ product: 'Meety Nexus', version: '0.4.1', commit: 'abc' });
  await answer({ product: 'Meety Nexus', version: '0.4.1', commit: 'abc' });
  fireEvent.click(screen.getByRole('switch', { name: 'Sound for new messages' }));
  await wait(0);
  expect(server.requests.at(-1)?.content).toEqual({ settings: { 'message.sound': 'off' } });
  server.settings = { version: 1, settings: { 'message.sound': 'off' } };
  await answer(server.settings);
  expect(screen.getByRole('switch', { name: 'Sound for new messages' })).not.toBeChecked();
  next(3);
  await act(() => server.event('conversations'));
  await wait(0);
  expect(sound.once).toEqual(['pop']);
});

test('messages: out of sight, the system shows who wrote, and a click opens the conversation', async () => {
  const chats = await withChats();
  const [summary] = chats.list;
  const next = (sequence: number) => {
    if (!summary?.last) throw new Error('A message is needed.');
    summary.last = { ...summary.last, id: `m${sequence}`, sequence, changedIn: sequence };
    summary.version = sequence;
    summary.unread = sequence - 1;
  };
  visible = false;
  next(2);
  await act(() => server.event('conversations'));
  await wait(0);
  expect(notifications.messages).toEqual([]); // Not allowed yet.

  notifications.permission = 'impossible'; // Android: no calls from a page,
  notifications.showsMessages = true; // but messages through the service worker.
  next(3);
  await act(() => server.event('conversations'));
  await wait(0);
  expect(notifications.messages).toHaveLength(1);
  notifications.messages = [];
  notifications.showsMessages = undefined;

  notifications.permission = 'granted';
  next(4);
  await act(() => server.event('conversations'));
  await wait(0);
  expect(notifications.messages).toEqual([
    {
      conversation: summary?.id,
      sender: summary?.last?.author?.displayName,
      count: 3,
      group: false,
    },
  ]);
  act(() => notifications.click());
  await wait(0);
  expect(
    screen.getByRole('heading', { name: summary?.last?.author?.displayName }),
  ).toBeInTheDocument();

  await goTo('Settings');
  server.requests = [];
  fireEvent.click(screen.getByRole('switch', { name: 'Notify me about messages' }));
  await wait(0);
  expect(server.requests.at(-1)).toMatchObject({
    path: '/account',
    content: { notifiesMessages: false },
  });
});

test('messages: reactions from the picker, and taken away again', async () => {
  const chats = await withChats();
  await goTo('Messages');
  await press('Carol');
  await press('Add reaction');
  const picker = screen.getByRole('dialog', { name: 'Choose an emoji' });
  await act(async () => {
    fireEvent.click(within(picker).getByRole('button', { name: '🎉' }));
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(chats.changes).toContain('PUT /conversations/k/messages/m1/reactions');
  expect(screen.queryByRole('dialog', { name: 'Choose an emoji' })).toBeNull();
  const chip = screen.getByRole('button', { name: '🎉 You' });
  expect(chip).toHaveAttribute('aria-pressed', 'true');

  await press('🎉 You');
  expect(screen.queryByRole('button', { name: '🎉 You' })).toBeNull();
});

test('messages: files are shown, downloaded, and sent', async () => {
  const chats = await withChats(0, true);
  const [first] = chats.messages.k ?? [];
  if (first) {
    first.text = '';
    first.attachments = [
      {
        id: 'f1',
        name: 'plan.png',
        contentType: 'image/png',
        size: 2048,
        width: 40,
        height: 30,
        available: true,
        inline: true,
      },
      {
        id: 'f2',
        name: 'report.pdf',
        contentType: 'application/pdf',
        size: 3_400_000,
        width: null,
        height: null,
        available: true,
        inline: false,
      },
      {
        id: 'f3',
        name: 'old.zip',
        contentType: 'application/zip',
        size: 10,
        width: null,
        height: null,
        available: false,
        inline: false,
      },
    ];
  }
  await goTo('Messages');
  await press('Carol');
  const chat = screen.getByRole('region', { name: 'Carol' });
  expect(within(chat).getByRole('img', { name: 'plan.png' })).toHaveAttribute(
    'src',
    '/api/v1/conversations/k/attachments/f1?inline=true',
  );
  expect(within(chat).getByRole('link', { name: 'Download report.pdf, 3.4 MB' })).toHaveAttribute(
    'href',
    '/api/v1/conversations/k/attachments/f2',
  );
  expect(within(chat).queryByRole('link', { name: /old\.zip/ })).toBeNull();
  expect(within(chat).getByText('Not available')).toBeInTheDocument();

  // A picture opens in the viewer, with buttons to open it in a tab and download it.
  await act(async () => {
    fireEvent.click(within(chat).getByRole('link', { name: 'Open plan.png' }));
    await vi.advanceTimersByTimeAsync(0);
  });
  const viewer = screen.getByRole('dialog', { name: 'Files: plan.png' });
  expect(within(viewer).getByRole('link', { name: 'Open in new tab: plan.png' })).toHaveAttribute(
    'href',
    '/api/v1/conversations/k/attachments/f1?inline=true',
  );
  expect(within(viewer).getByRole('link', { name: 'Download: plan.png' })).toHaveAttribute(
    'download',
    'plan.png',
  );
  await press('Close');
  expect(screen.queryByRole('dialog')).toBeNull();

  // The message downloads all its files that are there.
  const saved: string[] = [];
  const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (
    this: HTMLAnchorElement,
  ) {
    saved.push(`${this.download} ${this.getAttribute('href')}`);
  });
  await act(async () => {
    fireEvent.click(within(chat).getByRole('button', { name: 'Download all' }));
    await vi.advanceTimersByTimeAsync(1000);
  });
  click.mockRestore();
  expect(saved).toEqual([
    'plan.png /api/v1/conversations/k/attachments/f1',
    'report.pdf /api/v1/conversations/k/attachments/f2',
  ]);

  const picker = chat.querySelector<HTMLInputElement>('input[type="file"]');
  await act(async () => {
    if (picker) {
      fireEvent.change(picker, {
        target: { files: [new File(['hello'], 'note.txt', { type: 'text/plain' })] },
      });
    }
    await vi.advanceTimersByTimeAsync(0);
  });
  await act(async () => {
    fireEvent.keyDown(screen.getByLabelText('New message'), { key: 'Enter' });
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(chats.changes).toContain('POST /conversations/k/attachments?name=note.txt');
  expect(
    within(chat).getByRole('link', { name: 'Download note.txt, 5 bytes' }),
  ).toBeInTheDocument();
  expect(screen.queryByText('Files to send')).toBeNull();
});

test('messages: an edit removes files of a message and attaches new ones', async () => {
  const chats = await withChats(0, true);
  const [first] = chats.messages.k ?? [];
  if (first) {
    first.author = chats.details[0]?.members[0]?.user ?? null;
    first.attachments = [
      {
        id: 'f1',
        name: 'old.txt',
        contentType: 'text/plain',
        size: 3,
        width: null,
        height: null,
        available: true,
        inline: false,
      },
    ];
  }
  await goTo('Messages');
  await press('Carol');
  const chat = screen.getByRole('region', { name: 'Carol' });
  await act(async () => {
    fireEvent.click(within(chat).getByRole('button', { name: 'Edit' }));
    await vi.advanceTimersByTimeAsync(0);
  });
  await press('Remove old.txt');
  const picker = chat.querySelector<HTMLInputElement>('form.edit input[type="file"]');
  await act(async () => {
    if (picker) {
      fireEvent.change(picker, {
        target: { files: [new File(['new!'], 'new.txt', { type: 'text/plain' })] },
      });
    }
    await vi.advanceTimersByTimeAsync(0);
  });
  await press('Save');
  expect(chats.changes).toContain('PATCH /conversations/k/messages/m1');
  expect(first?.attachments?.map(({ name }) => name)).toEqual(['new.txt']);
  expect(within(chat).getByRole('link', { name: 'Download new.txt, 4 bytes' })).toBeInTheDocument();
});

test('messages: an edit of a message changed elsewhere keeps the draft and shows the message as it is', async () => {
  const chats = await withChats(0);
  const [first] = chats.messages.k ?? [];
  if (first) first.author = chats.details[0]?.members[0]?.user ?? null;
  await goTo('Messages');
  await press('Carol');
  const chat = screen.getByRole('region', { name: 'Carol' });
  await act(async () => {
    fireEvent.click(within(chat).getByRole('button', { name: 'Edit' }));
    await vi.advanceTimersByTimeAsync(0);
  });
  if (first) Object.assign(first, { text: 'From elsewhere', contentRevision: 2, changedIn: 99 });
  const box = within(chat).getByRole('textbox', { name: 'Message' });
  fireEvent.change(box, { target: { value: 'Mine' } });
  await press('Save');
  expect(within(chat).getByText('Changed meanwhile. Check, then save again.')).toBeInTheDocument();
  expect(within(chat).getByRole('textbox', { name: 'Message' })).toHaveValue('Mine');

  await press('Save');
  expect(first?.text).toBe('Mine');
  expect(first?.contentRevision).toBe(3);
});

test('messages: an edit saves against the revision it began from, also after the change has arrived', async () => {
  const chats = await withChats(0);
  const [first] = chats.messages.k ?? [];
  if (first) first.author = chats.details[0]?.members[0]?.user ?? null;
  await goTo('Messages');
  await press('Carol');
  const chat = screen.getByRole('region', { name: 'Carol' });
  await act(async () => {
    fireEvent.click(within(chat).getByRole('button', { name: 'Edit' }));
    await vi.advanceTimersByTimeAsync(0);
  });
  fireEvent.change(within(chat).getByRole('textbox', { name: 'Message' }), {
    target: { value: 'Mine' },
  });
  // The phone's edit arrives on this screen while the draft is open.
  chats.version++;
  if (first)
    Object.assign(first, { text: 'From the phone', contentRevision: 2, changedIn: chats.version });
  await act(() => server.event('conversations'));
  await wait(0);

  await press('Save');
  expect(first?.text).toBe('From the phone'); // Not overwritten unseen.
  expect(within(chat).getByText('Changed meanwhile. Check, then save again.')).toBeInTheDocument();
  expect(within(chat).getByRole('textbox', { name: 'Message' })).toHaveValue('Mine');
  await press('Save'); // Now knowingly.
  expect(first?.text).toBe('Mine');
});

test('messages: an edit with a refused file is not sent, and keeps its draft', async () => {
  const chats = await withChats(0, true);
  const [first] = chats.messages.k ?? [];
  if (first) first.author = chats.details[0]?.members[0]?.user ?? null;
  await goTo('Messages');
  await press('Carol');
  const chat = screen.getByRole('region', { name: 'Carol' });
  await act(async () => {
    fireEvent.click(within(chat).getByRole('button', { name: 'Edit' }));
    await vi.advanceTimersByTimeAsync(0);
  });
  fireEvent.change(within(chat).getByRole('textbox', { name: 'Message' }), {
    target: { value: 'With a file' },
  });
  const picker = chat.querySelector<HTMLInputElement>('form.edit input[type="file"]');
  await act(async () => {
    if (picker) {
      fireEvent.change(picker, {
        target: { files: [new File(['x'], 'refused.exe', { type: 'text/plain' })] },
      });
    }
    await vi.advanceTimersByTimeAsync(0);
  });
  chats.changes.length = 0;
  await press('Save');
  expect(chats.changes.filter((change) => change.startsWith('PATCH'))).toEqual([]);
  expect(within(chat).getByRole('textbox', { name: 'Message' })).toHaveValue('With a file');
});

test('messages: no files where the server takes none', async () => {
  await withChats();
  await goTo('Messages');
  await press('Carol');
  expect(screen.queryByRole('button', { name: 'Attach files' })).toBeNull();
});

test('messages: web addresses in them can be clicked', async () => {
  const chats = await withChats();
  const [first] = chats.messages.k ?? [];
  if (first) first.text = 'Menu: https://example.com/menu';
  await goTo('Messages');
  await press('Carol');
  expect(screen.getByRole('link', { name: 'https://example.com/menu' })).toHaveAttribute(
    'target',
    '_blank',
  );
});

test('five minutes before the time limit, the call says so', async () => {
  await connect({ ...call('1', 'ready', 3, 400), onThisDevice: true });
  const card = within(screen.getByRole('region', { name: /call$/ }));
  expect(card.queryByText('The call ends in 5 minutes.')).toBeNull();
  await wait(101_000);
  expect(card.getByText('The call ends in 5 minutes.')).toBeInTheDocument();
});
