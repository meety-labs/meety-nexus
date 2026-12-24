import { fireEvent, render, screen, within } from '@testing-library/react';
import { version as uiVersion } from '@meety-labs/ui';
import type { Call, HistoryState, OwnDevice, PastCall, WakeState } from '../app';
import { CallPanel } from './CallCard';
import { DevicesView } from './Devices';
import { HistoryView } from './History';
import { SettingsView } from './Settings';
import { SignInForm } from './SignIn';
import type { CallControls } from './useCallControls';

// The views need no client: they show what they are given and report what the user does.

const past = (id: string, rest: Partial<PastCall> = {}): PastCall => ({
  id,
  type: 'audio',
  role: 'recipient',
  state: 'missed',
  missed: true,
  new: false,
  failure: null,
  endReason: null,
  canCall: true,
  startedAt: '2026-12-10T08:30:00Z',
  otherUser: { id: 'u', displayName: 'Bob', picture: null },
  ...rest,
});
const history = (calls: PastCall[] | null, rest: Partial<HistoryState> = {}): HistoryState => ({
  missedOnly: false,
  calls,
  more: false,
  fresh: new Set(),
  unseen: 0,
  ...rest,
});
const noop = () => undefined;

const display = {
  text: 'default',
  messages: 'default',
  zoom: 'default',
  messageButtons: false,
} as const;

test('history: rows, filters and the question before clearing', () => {
  const onCall = vi.fn();
  const onAsk = vi.fn();
  const onFilter = vi.fn();
  const { rerender } = render(
    <HistoryView
      history={history([past('1')], { unseen: 1 })}
      onFilter={onFilter}
      canCall
      onCall={onCall}
      canChange
      onOlder={noop}
      asking={false}
      onAsk={onAsk}
      onClear={noop}
      problem=""
    />,
  );
  fireEvent.click(screen.getByRole('button', { name: 'Missed 1' }));
  expect(onFilter).toHaveBeenCalledWith(true);
  fireEvent.click(screen.getByRole('button', { name: 'Video call to Bob' }));
  expect(onCall).toHaveBeenCalledWith('u', 'video');
  fireEvent.click(screen.getByRole('button', { name: 'Clear history' }));
  expect(onAsk).toHaveBeenCalledWith(true);

  rerender(
    <HistoryView
      history={history([past('1')])}
      onFilter={onFilter}
      canCall={false}
      onCall={onCall}
      canChange
      onOlder={noop}
      asking
      onAsk={onAsk}
      onClear={noop}
      problem="Too many attempts. Wait a minute."
    />,
  );
  expect(screen.getByRole('button', { name: 'Video call to Bob' })).toBeDisabled();
  expect(screen.getByRole('group', { name: 'Clear history' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Keep' })).toHaveFocus();
  expect(screen.getByRole('alert')).toHaveTextContent('Too many attempts.');
});

test('devices: a question at the device it is about', () => {
  const device: OwnDevice = {
    id: 'd2',
    name: 'Phone',
    enrolledAt: '2026-12-10T08:30:00Z',
    lastContactAt: '2026-12-10T09:30:00Z',
    connected: false,
    current: false,
  };
  const onRemove = vi.fn();
  render(
    <DevicesView
      devices={[device]}
      editing={{ id: 'd2', mode: 'remove' }}
      onEdit={noop}
      onRename={noop}
      onRemove={onRemove}
      canChange
      problemAt="d2"
      problem="This device is no longer in the list."
      offer={null}
      copied={null}
      onAdd={noop}
      onCopy={noop}
      onCloseOffer={noop}
    />,
  );
  const question = screen.getByRole('group', { name: 'Remove' });
  expect(question).toHaveTextContent('Remove Phone? It is signed out at once.');
  fireEvent.click(within(question).getByRole('button', { name: 'Remove' }));
  expect(onRemove).toHaveBeenCalledWith(device);
  expect(screen.getByRole('listitem')).toHaveTextContent('This device is no longer in the list.');
});

test('settings: theme, ringing and version', () => {
  const onRinging = vi.fn();
  const onPreview = vi.fn();
  render(
    <SettingsView
      theme="system"
      onTheme={noop}
      display={display}
      onDisplay={noop}
      ringing={{ sound: true, tone: 'classic', messageSound: true, messageTone: 'pop' }}
      canChange
      onRinging={onRinging}
      onPreview={onPreview}
      notifications="denied"
      onAllowNotifications={noop}
      problem=""
      userName="Alice"
      version="0.4.1"
      extra={<section aria-label="Desktop">Start at login</section>}
    />,
  );
  // The settings of the program that shows the client come before "About".
  const extra = screen.getByRole('region', { name: 'Desktop' });
  expect(extra.compareDocumentPosition(screen.getByText('Signed in as'))).toBe(
    Node.DOCUMENT_POSITION_FOLLOWING,
  );
  fireEvent.change(screen.getByRole('combobox', { name: 'Tone' }), { target: { value: 'soft' } });
  expect(onPreview).toHaveBeenCalledWith('soft');
  expect(onRinging).toHaveBeenCalledWith({ tone: 'soft' });
  fireEvent.click(screen.getByRole('switch', { name: 'Sound for incoming calls' }));
  expect(onRinging).toHaveBeenCalledWith({ sound: false });
  expect(screen.getByText('This browser blocks notifications from Nexus.')).toBeInTheDocument();
  expect(screen.getByText('0.4.1')).toBeInTheDocument();
  expect(screen.getByText(uiVersion)).toBeInTheDocument();
});

test('settings: text and display size, and the message buttons with messages', () => {
  const onDisplay = vi.fn();
  render(
    <SettingsView
      theme="system"
      onTheme={noop}
      display={{ ...display, zoom: 'large' }}
      onDisplay={onDisplay}
      ringing={{ sound: true, tone: 'classic', messageSound: true, messageTone: 'pop' }}
      canChange
      onRinging={noop}
      onPreview={noop}
      notifications="granted"
      onAllowNotifications={noop}
      messages
      problem=""
      userName="Alice"
      version="0.4.8"
    />,
  );
  expect(screen.getByRole('combobox', { name: 'Display size' })).toHaveValue('large');
  fireEvent.change(screen.getByRole('combobox', { name: 'Text size' }), {
    target: { value: 'larger' },
  });
  expect(onDisplay).toHaveBeenCalledWith({ text: 'larger' });
  fireEvent.change(screen.getByRole('combobox', { name: 'Message text size' }), {
    target: { value: 'large' },
  });
  expect(onDisplay).toHaveBeenCalledWith({ messages: 'large' });
  fireEvent.click(screen.getByRole('switch', { name: 'Always show message buttons' }));
  expect(onDisplay).toHaveBeenCalledWith({ messageButtons: true });
});

test('settings: waking this device for calls, only where it is possible', () => {
  const onWakes = vi.fn();
  const view = (wakes: WakeState) => (
    <SettingsView
      theme="system"
      onTheme={noop}
      display={display}
      onDisplay={noop}
      ringing={{ sound: true, tone: 'classic', messageSound: true, messageTone: 'pop' }}
      canChange
      onRinging={noop}
      onPreview={noop}
      notifications="granted"
      onAllowNotifications={noop}
      wakes={wakes}
      onWakes={onWakes}
      problem=""
      userName="Alice"
      version="0.4.6"
    />
  );
  const { rerender } = render(view('impossible'));
  const name = 'Notify me about calls on this device';
  expect(screen.queryByRole('switch', { name })).not.toBeInTheDocument();

  rerender(view('off'));
  fireEvent.click(screen.getByRole('switch', { name }));
  expect(onWakes).toHaveBeenCalledWith(true);
  rerender(view('on'));
  fireEvent.click(screen.getByRole('switch', { name }));
  expect(onWakes).toHaveBeenLastCalledWith(false);

  rerender(view('homeScreen'));
  expect(screen.getByRole('switch', { name })).toBeDisabled();
  expect(screen.getByText(/Add Nexus to the Home Screen first/)).toBeInTheDocument();
});

test('sign in: the offered code is filled in, and sent only on request', () => {
  const onSignIn = vi.fn();
  render(
    <SignInForm
      offeredCode="ABCD"
      deviceName="Chrome on Linux"
      onSignIn={onSignIn}
      busy={false}
      problem=""
    />,
  );
  expect(onSignIn).not.toHaveBeenCalled();
  fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));
  expect(onSignIn).toHaveBeenCalledWith('ABCD', 'Chrome on Linux');
});

test('a call: the meeting comes from outside, actions go out', () => {
  const controls: CallControls = {
    busy: false,
    problemFor: () => '',
    act: vi.fn(),
    again: vi.fn(),
    close: vi.fn(),
    silence: vi.fn(),
  };
  const ready: Call = {
    id: '1',
    type: 'video',
    role: 'caller',
    state: 'ready',
    onThisDevice: true,
    otherUser: { id: 'u', displayName: 'Bob', picture: null },
    endsAt: null,
    version: 4,
    failure: null,
    endReason: null,
  };
  render(
    <CallPanel
      call={ready}
      doubtful={false}
      connected
      rings={false}
      meeting={<a href="#meeting">Join</a>}
      controls={controls}
    />,
  );
  expect(screen.getByRole('link', { name: 'Join' })).toBeInTheDocument();
  fireEvent.click(screen.getByRole('button', { name: 'End call' }));
  expect(controls.act).toHaveBeenCalledWith('1', 'hang-up');
});
