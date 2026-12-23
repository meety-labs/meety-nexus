import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { StrictMode } from 'react';
import { Session } from '../api';
import { alice, Server, status } from '../test/server';
import { App } from './App';

const minute = 60_000;
let server: Server;
let session: Session;

function open(setupCode: string | null = null) {
  session = new Session(server.fetch);
  render(
    <StrictMode>
      <App session={session} setupCode={setupCode} />
    </StrictMode>,
  );
}

async function openSignedIn(hash = '') {
  location.hash = hash;
  server.signedIn = true;
  server.ends = Date.now() + server.minutes * minute;
  open();
  await screen.findByText('root');
}

const pass = (milliseconds: number) => act(() => vi.advanceTimersByTimeAsync(milliseconds));
const type = (label: string, value: string) =>
  fireEvent.change(screen.getByLabelText(label), { target: { value } });
const click = (name: string | RegExp) => fireEvent.click(screen.getByRole('button', { name }));

beforeEach(() => {
  vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date('2026-12-11T09:00:00Z') });
  server = new Server();
  location.hash = '';
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
});

describe('signing in', () => {
  it('says what is wrong, and then opens the overview', async () => {
    open();
    await screen.findByRole('button', { name: 'Sign in' });
    type('Name', 'root');
    type('Password', 'wrong');
    click('Sign in');
    expect(await screen.findByText('Name or password is wrong.')).toBeVisible();
    type('Password', 'right');
    click('Sign in');
    expect(await screen.findByRole('heading', { name: 'Overview' })).toHaveFocus();
  });

  it('sets the first password with the code of the link', async () => {
    open('good');
    type('Password', 'a long password');
    type('Password again', 'another password');
    expect(screen.getByText('The passwords differ.')).toBeVisible();
    type('Password again', 'a long password');
    click('Save and sign in');
    await screen.findByText('root');
    expect(server.asked.find(({ path }) => path === 'setup')?.content).toEqual({
      code: 'good',
      password: 'a long password',
    });
  });

  it('waits for a server that is away', async () => {
    server.away = true;
    open();
    expect(await screen.findByText(/Trying again/)).toBeVisible();
    server.away = false;
    await pass(5_000);
    expect(await screen.findByRole('button', { name: 'Sign in' })).toBeVisible();
  });
});

describe('a session', () => {
  it('ends without a person, although the page goes on asking, and leaves nothing on the page', async () => {
    await openSignedIn();
    await screen.findByText('Alice Ahl');
    await pass(28 * minute + 1_000);
    expect(screen.getByText(/signed out soon/)).toBeVisible();
    await pass(2 * minute);
    expect(screen.getByText('Your session has ended.')).toBeVisible();
    expect(screen.queryByText('Alice Ahl')).toBeNull();
    expect(server.asked.some(({ byPerson }) => byPerson)).toBe(false);
  });

  it('lasts while somebody uses the page', async () => {
    await openSignedIn('#/account');
    for (let i = 0; i < 4; i++) {
      await pass(20 * minute);
      act(() => session.acted());
      await pass(100);
    }
    expect(screen.getByText('root')).toBeVisible();
    expect(server.asked.filter(({ byPerson }) => byPerson)).toHaveLength(4);
  });

  it('that was ended elsewhere closes the page', async () => {
    await openSignedIn();
    server.signedIn = false;
    await pass(5_100);
    expect(await screen.findByText('Your session has ended.')).toBeVisible();
  });
});

describe('something dangerous', () => {
  it('asks for the password, and then does it', async () => {
    server.confirmed = false;
    await openSignedIn(`#/users/${alice.id}`);
    fireEvent.click(await screen.findByRole('button', { name: 'Delete…' }));
    click('Delete');
    const dialog = within(await screen.findByRole('dialog'));
    fireEvent.change(dialog.getByLabelText('Password'), { target: { value: 'wrong' } });
    fireEvent.click(dialog.getByRole('button', { name: 'Continue' }));
    expect(await dialog.findByText('The password is wrong.')).toBeVisible();
    fireEvent.change(dialog.getByLabelText('Password'), { target: { value: 'right' } });
    fireEvent.click(dialog.getByRole('button', { name: 'Continue' }));
    expect(await screen.findByRole('heading', { name: 'Users' })).toBeVisible();
    expect(server.count('DELETE', `users/${alice.id}`)).toBe(2);
  });

  it('does nothing if the password is refused', async () => {
    server.confirmed = false;
    await openSignedIn('#/recovery');
    expect(await screen.findByText(/1 of these calls have a meeting/)).toBeVisible();
    click('Sign out everybody…');
    click('Sign out everybody');
    fireEvent.click(
      within(await screen.findByRole('dialog')).getByRole('button', { name: 'Cancel' }),
    );
    expect(await screen.findByText('Nothing was changed.')).toBeVisible();
    expect(server.count('POST', 'recovery/revoke-all')).toBe(1);
  });
});

describe('files', () => {
  it('shows the store and its checks, and sets aside unknown files only when asked twice', async () => {
    await openSignedIn('#/files');
    expect(await screen.findByText('In use')).toBeVisible();
    expect(screen.getByText(/Unknown files wait for you since/)).toBeVisible();
    expect(screen.getByRole('link', { name: 'Alice' })).toHaveAttribute(
      'href',
      `#/users/${alice.id}`,
    );

    click('Check lost ones');
    expect(await screen.findByText('Checking… 0')).toBeVisible(); // A job on the server, followed until it ends.
    await act(() => vi.advanceTimersByTimeAsync(1_000));
    expect(await screen.findByText('Checked 1: 0 lost, 1 found again.')).toBeVisible();
    expect(server.count('GET', 'jobs/verify')).toBe(1);

    click('Count');
    expect(await screen.findByText(/That is many/)).toBeVisible();
    expect(server.count('POST', 'files/sweep')).toBe(1);
    click('Set aside…');
    click('Set aside');
    expect(await screen.findByText('Set aside 30.')).toBeVisible();

    expect(await screen.findByText(/30 files are set aside/)).toBeVisible();
    click('Put back');
    expect(await screen.findByText('Put back 30; 0 lost files are ready again.')).toBeVisible();
  });
});

describe('the overview', () => {
  it('shows what is not available as that, and not as zero', async () => {
    server.status = { ...status, database: null, calls: null, accounts: null };
    await openSignedIn();
    const database = within(await screen.findByRole('region', { name: 'Database' }));
    expect(database.getByText('not available')).toBeVisible();
    expect(screen.getByRole('region', { name: 'Nexus' })).toHaveTextContent('512 MB');
    expect(screen.queryByText(/^0$/)).toBeNull();
  });

  it('says that Meety is too old, and what it needs', async () => {
    const meety = status.meety && { ...status.meety, version: '0.3.2', updateTo: '0.4.0' };
    server.status = { ...status, meety };
    await openSignedIn();
    expect(await screen.findByRole('region', { name: 'Meety' })).toHaveTextContent(
      'Too old: update to 0.4.0',
    );
  });

  it('says why the mail server does not take a test mail', async () => {
    await openSignedIn();
    expect(await screen.findByRole('region', { name: 'Mail' })).toHaveTextContent('Last sent');
    type('Send a test mail to', 'root@example.com');
    click('Send');
    expect(
      await screen.findByText('The mail server refuses the user name or password.'),
    ).toBeVisible();
  });

  it('keeps the last values while Nexus is away, and goes on by itself', async () => {
    await openSignedIn();
    await screen.findByText('Alice Ahl');
    server.away = true;
    await pass(5_100);
    expect(screen.getByText(/Trying again/)).toBeVisible();
    expect(screen.getByText('Alice Ahl')).toBeVisible();
    server.away = false;
    server.withoutDatabase = true;
    await pass(5_100);
    expect(screen.getByText(/cannot use its database/)).toBeVisible();
    server.withoutDatabase = false;
    await pass(5_100);
    await waitFor(() => expect(screen.queryByText(/Trying again/)).toBeNull());
  });

  it('asks nothing while nobody can see it', async () => {
    await openSignedIn();
    await screen.findByText('Alice Ahl');
    const hidden = vi.spyOn(document, 'hidden', 'get').mockReturnValue(true);
    await pass(6_000);
    const before = server.count('GET', 'status');
    await pass(minute);
    expect(server.count('GET', 'status')).toBe(before);
    hidden.mockReturnValue(false);
    act(() => void document.dispatchEvent(new Event('visibilitychange')));
    await waitFor(() => expect(server.count('GET', 'status')).toBe(before + 1));
  });
});

describe('the defaults', () => {
  it('change what new users get', async () => {
    await openSignedIn('#/users');
    const box = await screen.findByRole('checkbox', { name: 'Remove location from photos' });
    expect(box).toBeChecked();
    fireEvent.click(box);
    await waitFor(() => expect(server.newUsersRemovePhotoLocation).toBe(false));
    await waitFor(() => expect(box).not.toBeChecked());
  });
});

describe('a user', () => {
  it('gets a code that is shown only once', async () => {
    await openSignedIn(`#/users/${alice.id}`);
    fireEvent.click(await screen.findByRole('button', { name: 'Create code' }));
    expect(await screen.findByText('ABCD-EFGH')).toBeVisible();
    act(() => {
      location.hash = '#/users';
    });
    fireEvent.click(await screen.findByRole('link', { name: 'alice' }));
    act(() => {
      location.hash = `#/users/${alice.id}`;
    });
    expect(await screen.findByText(/There is an unused code/)).toBeVisible();
    expect(screen.queryByText('ABCD-EFGH')).toBeNull();
  });

  it('gets an e-mail address after the password, and loses the picture', async () => {
    server.confirmed = false;
    await openSignedIn(`#/users/${alice.id}`);
    await screen.findByLabelText('E-mail');
    type('E-mail', 'alice@example.com');
    const form = screen.getByRole('form', { name: 'E-mail address' });
    fireEvent.click(within(form).getByRole('button', { name: 'Save' }));
    const dialog = within(await screen.findByRole('dialog'));
    fireEvent.change(dialog.getByLabelText('Password'), { target: { value: 'right' } });
    fireEvent.click(dialog.getByRole('button', { name: 'Continue' }));
    await waitFor(() => expect(server.user.email).toBe('alice@example.com'));

    expect(screen.getByRole('img', { name: 'Picture of Alice Ahl' })).toBeVisible();
    click('Remove…');
    click('Remove');
    await waitFor(() => expect(screen.queryByRole('img', { name: /^Picture/ })).toBeNull());
  });

  it('can be disabled and enabled', async () => {
    await openSignedIn(`#/users/${alice.id}`);
    fireEvent.click(await screen.findByRole('button', { name: 'Disable…' }));
    click('Disable');
    fireEvent.click(await screen.findByRole('button', { name: 'Enable' }));
    expect(await screen.findByRole('button', { name: 'Disable…' })).toBeVisible();
  });
});

it('audit records go back in time', async () => {
  await openSignedIn('#/audit');
  fireEvent.click(await screen.findByRole('button', { name: 'Older' }));
  await waitFor(() => expect(screen.getAllByRole('cell', { name: 'Create code' })).toHaveLength(2));
  expect(server.asked.at(-1)?.path).toBe('audit?before=2');
  fireEvent.change(screen.getByLabelText('Action'), { target: { value: 'deleteUser' } });
  await waitFor(() => expect(server.asked.at(-1)?.path).toBe('audit?action=deleteUser'));
});

describe('invitations', () => {
  it('creates one with a chosen validity, shows the link and QR code, and withdraws it', async () => {
    const copied = vi.fn(() => Promise.resolve());
    Object.assign(navigator, { clipboard: { writeText: copied } });
    await openSignedIn('#/invitations');
    expect(await screen.findByText('No invitations yet.')).toBeVisible();

    type('E-mail (optional)', 'dave@example.com');
    type('Note (optional)', 'Dave from sales');
    fireEvent.change(screen.getByLabelText('Valid for'), { target: { value: '168' } });
    click('Create and send');
    expect(await screen.findByRole('img', { name: 'QR code of the link' })).toHaveAttribute(
      'src',
      'data:image/png;base64,iVBORw0KGgo=',
    );
    const asked = server.asked.find(
      (asked) => asked.method === 'POST' && asked.path === 'invitations',
    )?.content as {
      email: string;
      note: string;
      expiresAt: string;
    };
    expect(asked).toMatchObject({ email: 'dave@example.com', note: 'Dave from sales' });
    expect(Date.parse(asked.expiresAt) - Date.parse('2026-12-18T09:00:00Z')).toBeLessThan(5_000);
    expect(screen.getByText('A mail with the link goes to dave@example.com.')).toBeVisible();
    expect(screen.getByText('https://nexus.test/#invite=WXYZ-1234-5678')).toBeVisible();
    expect(screen.getByRole('link', { name: 'Download QR code' })).toHaveAttribute(
      'download',
      'nexus-invitation.png',
    );
    click('Copy link');
    expect(await screen.findByText('Copied.')).toBeVisible();
    expect(copied).toHaveBeenCalledWith('https://nexus.test/#invite=WXYZ-1234-5678');
    expect(screen.getByLabelText('E-mail (optional)')).toHaveValue(''); // Ready for the next one.

    const row = (await screen.findByText('dave@example.com, Dave from sales')).closest('tr');
    if (!row) throw new Error('No row');
    expect(within(row).getByText(/^Open until/)).toBeVisible();
    fireEvent.click(within(row).getByRole('button', { name: 'Withdraw' }));
    expect(await within(row).findByText(/^Withdrawn/)).toBeVisible();
    expect(within(row).queryByRole('button', { name: 'Withdraw' })).toBeNull();

    click('Done');
    expect(screen.queryByRole('img', { name: 'QR code of the link' })).toBeNull();
  });

  it('can end at a chosen time, and without mail only offers the link', async () => {
    server.mail = false;
    await openSignedIn('#/invitations');
    await screen.findByText('No invitations yet.');
    expect(screen.getByLabelText('E-mail (optional)')).toBeDisabled();
    expect(screen.getByText('Mail is off. Pass on the link or QR code.')).toBeVisible();
    expect(
      within(screen.getByLabelText('Valid for'))
        .getAllByRole('option')
        .map((option) => option.textContent),
    ).toEqual(['1 day', '3 days', '7 days', '30 days', 'Until…']);
    expect(screen.getByLabelText('Valid for')).toHaveValue('72');

    fireEvent.change(screen.getByLabelText('Valid for'), { target: { value: 'custom' } });
    type('Valid until', '2026-12-20T18:30');
    click('Create');
    await screen.findByRole('img', { name: 'QR code of the link' });
    expect(
      server.asked.find((asked) => asked.method === 'POST' && asked.path === 'invitations')
        ?.content,
    ).toEqual({
      expiresAt: new Date('2026-12-20T18:30').toISOString(),
      email: null,
      note: null,
    });
  });
});
