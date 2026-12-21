import { act, fireEvent, render, screen, within } from '@testing-library/react';
import { Client, type OwnDevice, type Platform } from '../app';
import { Api } from '../test/api';
import { FakeServer } from '../test/fakeServer';
import { fakePlatform } from '../test/platform';
import { App } from './App';

const alice = { id: 'u', loginName: 'alice', displayName: 'Alice', picture: null };
const signedIn = { device: { id: 'd1', name: 'Laptop' }, user: alice };
const url = 'https://nexus.test/#code=ABCD-EFGH-JKMN';
const device = (id: string, name: string, rest: Partial<OwnDevice> = {}): OwnDevice => ({
  id,
  name,
  enrolledAt: '2026-12-10T08:30:00Z',
  lastContactAt: '2026-12-10T09:30:00Z',
  connected: false,
  current: false,
  ...rest,
});
const laptop = device('d1', 'Laptop', { current: true, connected: true });
const phone = device('d2', 'Phone');

let server: FakeServer;

const open = async (platform: Partial<Platform> = {}, me: [unknown, number?] = [signedIn]) => {
  vi.useFakeTimers();
  server = new FakeServer();
  render(
    <App
      client={new Client(new Api({ fetch: server.fetch }), fakePlatform(platform), () => 0.5)}
    />,
  );
  await answer(...me);
};
const connect = async () => {
  await act(() => server.event('sync'));
  await answer({ revision: 1, current: null });
};
const answer = (body: unknown, status = 200) => act(() => server.answer(body, status));
const news = async (revision: number, devices: OwnDevice[]) => {
  await act(() => server.event('call', { revision }));
  await answer({ revision, current: null });
  expect(await answer({ devices })).toBe('/devices');
};
const press = (name: string, within_ = screen.getByRole('region', { name: 'My devices' })) =>
  act(async () => {
    fireEvent.click(within(within_).getByRole('button', { name }));
    await vi.advanceTimersByTimeAsync(0);
  });
/** The names in the list: the text of a row before its state. */
const names = () =>
  screen
    .getAllByRole('listitem')
    .map((item) => item.textContent?.replace(/(This device)?(Connected|Last contact).*/, ''));
/** The page of the devices. */
const showDevices = () =>
  act(async () => {
    fireEvent.click(screen.getByRole('button', { name: 'Devices' }));
    await vi.advanceTimersByTimeAsync(0);
  });

afterEach(() => vi.useRealTimers());

test('a second device gets a code, appears in the list, is renamed and removed', async () => {
  const copied: string[] = [];
  await open({
    copy: (text) => {
      copied.push(text);
      return Promise.resolve();
    },
  });
  await connect();
  expect(server.requests).toHaveLength(0); // Nobody looks at the devices yet.
  await showDevices();
  await answer({ devices: [laptop] });
  expect(names()).toEqual(['Laptop']);
  expect(screen.getByText('This device')).toBeInTheDocument();

  await press('Add a device');
  expect(await answer({ code: 'ABCD-EFGH-JKMN', url, secondsLeft: 600 }, 201)).toBe(
    '/devices/codes',
  );
  expect(screen.getByText('ABCD-EFGH-JKMN')).toBeInTheDocument();
  expect(screen.getByRole('img', { name: 'QR code of the link' })).toBeInTheDocument();
  expect(screen.getByText('Works once, for 10 minutes.')).toBeInTheDocument();
  await press('Copy link');
  expect(copied).toEqual([url]);

  await news(2, [phone, laptop]);
  expect(screen.getByText('Phone is signed in.')).toBeInTheDocument();
  expect(screen.queryByText('ABCD-EFGH-JKMN')).toBeNull();
  expect(names()).toEqual(['Phone', 'Laptop']);

  await press('Rename Phone');
  fireEvent.change(screen.getByLabelText('New name'), { target: { value: 'My phone' } });
  await press('Save');
  expect(server.requests[0]?.content).toEqual({ name: 'My phone' });
  expect(await answer(null, 204)).toBe('/devices/d2');
  await news(3, [{ ...phone, name: 'My phone' }, laptop]);

  await press('Remove My phone');
  expect(screen.getByText('Remove My phone? It is signed out at once.')).toBeInTheDocument();
  await press('Remove');
  expect(await answer({ type: 'urn:meety-nexus:device-not-found' }, 404)).toBe('/devices/d2'); // Gone already.
  await news(4, [laptop]);
  expect(names()).toEqual(['Laptop']);
});

test('a code that nobody has used disappears when it expires', async () => {
  await open();
  await connect();
  await showDevices();
  await answer({ devices: [laptop] });
  await press('Add a device');
  await answer({ code: 'ABCD-EFGH-JKMN', url, secondsLeft: 60 }, 201);
  await act(() => vi.advanceTimersByTimeAsync(59_000));
  expect(screen.getByText('ABCD-EFGH-JKMN')).toBeInTheDocument();
  await act(() => vi.advanceTimersByTimeAsync(1_000));
  expect(screen.queryByText('ABCD-EFGH-JKMN')).toBeNull();
});

test('signing out the only device warns first', async () => {
  await open();
  await connect();
  await showDevices();
  await answer({ devices: [laptop] });
  await press('Sign out');
  expect(
    screen.getByText('This is your only device. To come back you need a code from the operator.'),
  ).toBeInTheDocument();
  await press('Cancel');
  await press('Sign out');
  await press('Sign out', screen.getByRole('group', { name: 'Sign out' }));
  await answer({}, 503);
  expect(screen.getAllByRole('alert').at(-2)).toHaveTextContent('Nexus cannot be reached.');
  await press('Sign out', screen.getByRole('group', { name: 'Sign out' }));
  expect(await answer(null, 204)).toBe('/devices/current');
  expect(screen.getByLabelText('Code')).toHaveValue('');
  expect(screen.queryByTitle('Alice')).toBeNull();
  expect(server.streams.at(-1)?.aborted).toBe(true);
});

test('a code in the address is filled in, and used only after a click', async () => {
  const forget = vi.fn();
  const platform: Partial<Platform> = {
    onCode: (listener) => {
      listener('ABCD-EFGH-JKMN');
      return () => undefined;
    },
    forgetCode: forget,
  };
  await open(platform, [{}, 401]);
  expect(screen.getByLabelText('Code')).toHaveValue('ABCD-EFGH-JKMN');
  expect(server.requests).toHaveLength(0);
  expect(forget).not.toHaveBeenCalled();
  await act(async () => {
    fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(server.requests[0]?.content).toEqual({
    code: 'ABCD-EFGH-JKMN',
    deviceName: 'Chrome on Linux',
  });
  await answer(signedIn, 201);
  expect(forget).toHaveBeenCalled();
  expect(screen.getByTitle('Alice')).toBeInTheDocument();
  expect(screen.queryByRole('group', { name: 'Code' })).toBeNull();
});

test('an invitation in the address opens the form to create an account', async () => {
  const forget = vi.fn();
  vi.useFakeTimers();
  server = new FakeServer();
  server.invitation = { expiresAt: '2026-12-24T18:00:00Z', email: 'dave@example.com' };
  render(
    <App
      client={
        new Client(
          new Api({ fetch: server.fetch }),
          fakePlatform({
            onCode: (listener) => {
              listener('WXYZ-1234-5678');
              return () => undefined;
            },
            forgetCode: forget,
          }),
          () => 0.5,
        )
      }
    />,
  );
  await answer({}, 401);
  expect(screen.getByRole('heading', { name: 'Create an account' })).toBeVisible();
  expect(screen.queryByLabelText('Invitation code')).toBeNull(); // From the link.
  expect(screen.getByText('Your account gets the address dave@example.com.')).toBeVisible();
  fireEvent.change(screen.getByLabelText('Login name'), { target: { value: 'dave' } });
  fireEvent.change(screen.getByLabelText('Display name'), { target: { value: 'Dave Dahl' } });
  await act(async () => {
    fireEvent.click(screen.getByRole('button', { name: 'Create account' }));
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(server.requests[0]?.path).toBe('/accounts');
  expect(server.requests[0]?.content).toEqual({
    code: 'WXYZ-1234-5678',
    loginName: 'dave',
    displayName: 'Dave Dahl',
    deviceName: 'Chrome on Linux',
  });
  await answer({ type: 'urn:meety-nexus:login-name-taken' }, 409);
  expect(screen.getByText('This login name is taken. Choose another one.')).toBeVisible();

  fireEvent.change(screen.getByLabelText('Login name'), { target: { value: 'dave.dahl' } });
  fireEvent.change(screen.getByLabelText('Display name'), { target: { value: '' } });
  await act(async () => {
    fireEvent.click(screen.getByRole('button', { name: 'Create account' }));
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(server.requests[0]?.content).toMatchObject({ displayName: 'dave.dahl' });
  await answer({ device: { id: 'd1', name: 'Chrome on Linux' }, user: alice }, 201);
  expect(forget).toHaveBeenCalled();
  expect(screen.getByTitle('Alice')).toBeInTheDocument();
});

test('a code to sign in shows the sign-in form, and an invitation can be typed instead', async () => {
  await open({}, [{}, 401]);
  expect(screen.getByRole('heading', { name: 'Sign in' })).toBeVisible();
  fireEvent.click(screen.getByRole('button', { name: 'Create an account with an invitation' }));
  fireEvent.change(screen.getByLabelText('Invitation code'), {
    target: { value: 'wxyz 1234 5678' },
  });
  fireEvent.change(screen.getByLabelText('Login name'), { target: { value: 'dave' } });
  await act(async () => {
    fireEvent.click(screen.getByRole('button', { name: 'Create account' }));
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(server.requests[0]?.content).toMatchObject({ code: 'wxyz 1234 5678', loginName: 'dave' });
  await answer({ type: 'urn:meety-nexus:code-not-valid' }, 400);
  expect(screen.getByText('This code is not valid. Ask for a new one.')).toBeVisible();
  fireEvent.click(screen.getByRole('button', { name: 'I have an account' }));
  expect(screen.getByRole('heading', { name: 'Sign in' })).toBeVisible();
});

test('a browser that is signed in already does not use the code from a link', async () => {
  let offer: (code: string) => void = () => undefined;
  await open({
    onCode: (listener) => {
      offer = listener;
      return () => undefined;
    },
  });
  await connect();
  act(() => offer('ABCD-EFGH-JKMN'));
  const note = screen.getByRole('group', { name: 'Code' });
  expect(note).toHaveTextContent('This browser is signed in already.');
  await press('Close', note);
  expect(screen.queryByRole('group', { name: 'Code' })).toBeNull();
});

test('a link that cannot be copied says so', async () => {
  await open({ copy: () => Promise.reject(new Error('denied')) });
  await connect();
  await showDevices();
  await answer({ devices: [laptop] });
  await press('Add a device');
  await answer({ code: 'ABCD-EFGH-JKMN', url, secondsLeft: 600 }, 201);
  await press('Copy link');
  expect(screen.getByRole('button', { name: 'Copy link' })).toBeInTheDocument();
  expect(screen.getByText('The link could not be copied.')).toBeInTheDocument();
});
