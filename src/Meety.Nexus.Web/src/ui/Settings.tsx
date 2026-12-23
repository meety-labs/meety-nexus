import { useEffect, useState, type ReactNode } from 'react';
import {
  Button,
  ErrorMessage,
  ItemRow,
  Page,
  SectionHeading,
  Select,
  Switch,
  version as uiVersion,
} from '@meety-labs/ui';
import {
  messageTones,
  ringTones,
  type Client,
  type MessageTone,
  type Notifications,
  type OwnAccount,
  type Person,
  type Ringing,
  type RingTone,
  type ToneName,
  type WakeState,
} from '../app';
import { Account } from './Account';
import { sizes, type Display, type Size } from './display';
import { themes, type Theme } from './theme';
import { messageToneNames, toneNames } from './texts';
import { useLatest } from './useAction';

const themeNames: Record<Theme, string> = { system: 'As the system', light: 'Light', dark: 'Dark' };

/** The sizes this browser keeps, in the order shown. */
const sizeSettings = [
  { which: 'text', title: 'Text size', meta: undefined, id: 'textsize' },
  {
    which: 'messages',
    title: 'Message text size',
    meta: 'On top of the text size.',
    id: 'messagesize',
  },
  { which: 'zoom', title: 'Display size', meta: 'Text, buttons and icons.', id: 'zoomsize' },
] as const;

const sizeNames: Record<Size, string> = {
  small: 'Small',
  default: 'Default',
  large: 'Large',
  larger: 'Larger',
};

const notificationTexts: Record<Notifications['permission'], string> = {
  granted: 'Notifications are on in this browser.',
  denied: 'This browser blocks notifications from Nexus.',
  default: 'To see calls while you use another program.',
  impossible: 'This browser has none.',
};

const wakeTexts: Partial<Record<WakeState, string>> = {
  off: 'Even when Nexus is closed.',
  on: 'Even when Nexus is closed.',
  homeScreen: 'Add Nexus to the Home Screen first: Share, then Add to Home Screen.',
  blocked: 'This browser blocks notifications from Nexus.',
};

/** The settings. Shows only what it is given; the changes go out through the callbacks. */
export function SettingsView({
  theme,
  onTheme,
  display,
  onDisplay,
  ringing,
  canChange,
  onRinging,
  onPreview,
  notifications,
  onAllowNotifications,
  wakes = 'impossible',
  onWakes = () => undefined,
  messages = false,
  notifyMessages,
  onNotifyMessages = () => undefined,
  problem,
  userName,
  version,
  account,
  extra,
}: {
  theme: Theme;
  onTheme: (theme: Theme) => void;
  /** The sizes in this browser. */
  display: Display;
  onDisplay: (change: Partial<Display>) => void;
  /** Null until it is known. */
  ringing: Ringing | null;
  /** Connected: the ringing can be changed. */
  canChange: boolean;
  onRinging: (change: Partial<Ringing>) => void;
  /** Called inside the event, so that the browser lets it play. */
  onPreview: (tone: ToneName) => void;
  notifications: Notifications['permission'];
  onAllowNotifications: () => void;
  /** Whether the server wakes this device for calls while Nexus is closed. */
  wakes?: WakeState;
  /** Called inside the click, so that the browser may ask for permission. */
  onWakes?: (on: boolean) => void;
  /** The server offers messages: their sound can be chosen. */
  messages?: boolean;
  /** Whether devices are notified of new messages; unknown to servers before 0.5.0. */
  notifyMessages?: boolean;
  onNotifyMessages?: (on: boolean) => void;
  problem: string;
  userName: string | null;
  /** The version of the Nexus server; empty until it is known. */
  version: string;
  /** The own account, first. Servers before 0.5 have nothing to decide there. */
  account?: ReactNode;
  /** Settings of the program that shows the client, before "About". */
  extra?: ReactNode;
}) {
  return (
    <Page title="Settings">
      {account}

      <SectionHeading>Appearance</SectionHeading>
      <ItemRow
        title="Theme"
        labelFor="theme"
        trailing={
          <Select
            id="theme"
            value={theme}
            onChange={({ target }) => onTheme(target.value as Theme)}
          >
            {themes.map((choice) => (
              <option key={choice} value={choice}>
                {themeNames[choice]}
              </option>
            ))}
          </Select>
        }
      />
      {sizeSettings
        .filter(({ which }) => messages || which !== 'messages')
        .map(({ which, title, meta, id }) => (
          <ItemRow
            key={which}
            title={title}
            meta={meta}
            labelFor={id}
            trailing={
              <Select
                id={id}
                value={display[which]}
                onChange={({ target }) => onDisplay({ [which]: target.value as Size })}
              >
                {sizes.map((size) => (
                  <option key={size} value={size}>
                    {sizeNames[size]}
                  </option>
                ))}
              </Select>
            }
          />
        ))}
      {messages && (
        <ItemRow
          title="Always show message buttons"
          labelFor="messagebuttons"
          meta="Otherwise tap a message on touch screens."
          trailing={
            <Switch
              id="messagebuttons"
              checked={display.messageButtons}
              onChange={({ target }) => onDisplay({ messageButtons: target.checked })}
            />
          }
        />
      )}

      {ringing && (
        <section aria-labelledby="ringing">
          <SectionHeading id="ringing">Ringing</SectionHeading>
          <ItemRow
            title="Sound for incoming calls"
            labelFor="sound"
            trailing={
              <Switch
                id="sound"
                checked={ringing.sound}
                disabled={!canChange}
                onChange={({ target }) => onRinging({ sound: target.checked })}
              />
            }
          />
          <ItemRow
            title="Tone"
            labelFor="tone"
            trailing={
              <>
                <Select
                  id="tone"
                  value={ringing.tone}
                  disabled={!canChange || !ringing.sound}
                  onChange={({ target }) => {
                    const tone = target.value as RingTone;
                    onPreview(tone);
                    onRinging({ tone });
                  }}
                >
                  {ringTones.map((tone) => (
                    <option key={tone} value={tone}>
                      {toneNames[tone]}
                    </option>
                  ))}
                </Select>
                <Button disabled={!ringing.sound} onClick={() => onPreview(ringing.tone)}>
                  Play
                </Button>
              </>
            }
          />
          <ItemRow
            title="Notifications"
            meta={notificationTexts[notifications]}
            trailing={
              notifications === 'default' && (
                <Button onClick={onAllowNotifications}>Turn on notifications</Button>
              )
            }
          />
          {wakes !== 'impossible' && (
            <ItemRow
              title="Notify me about calls on this device"
              labelFor="wakes"
              meta={wakeTexts[wakes]}
              trailing={
                <Switch
                  id="wakes"
                  checked={wakes === 'on'}
                  disabled={wakes === 'homeScreen' || wakes === 'blocked'}
                  onChange={({ target }) => onWakes(target.checked)}
                />
              }
            />
          )}
          <ErrorMessage>{messages ? '' : problem}</ErrorMessage>
        </section>
      )}

      {ringing && messages && (
        <section aria-labelledby="messagesound">
          <SectionHeading id="messagesound">Messages</SectionHeading>
          {notifyMessages !== undefined && (
            <ItemRow
              title="Notify me about messages"
              labelFor="notify-messages"
              meta="Shows who wrote, never the text."
              trailing={
                <Switch
                  id="notify-messages"
                  checked={notifyMessages}
                  disabled={!canChange}
                  onChange={({ target }) => onNotifyMessages(target.checked)}
                />
              }
            />
          )}
          <ItemRow
            title="Sound for new messages"
            labelFor="messagesound-on"
            meta="Not for the conversation you are looking at."
            trailing={
              <Switch
                id="messagesound-on"
                checked={ringing.messageSound}
                disabled={!canChange}
                onChange={({ target }) => onRinging({ messageSound: target.checked })}
              />
            }
          />
          <ItemRow
            title="Sound"
            labelFor="messagetone"
            trailing={
              <>
                <Select
                  id="messagetone"
                  value={ringing.messageTone}
                  disabled={!canChange || !ringing.messageSound}
                  onChange={({ target }) => {
                    const tone = target.value as MessageTone;
                    onPreview(tone);
                    onRinging({ messageTone: tone });
                  }}
                >
                  {messageTones.map((tone) => (
                    <option key={tone} value={tone}>
                      {messageToneNames[tone]}
                    </option>
                  ))}
                </Select>
                <Button
                  disabled={!ringing.messageSound}
                  onClick={() => onPreview(ringing.messageTone)}
                >
                  Play
                </Button>
              </>
            }
          />
          <ErrorMessage>{problem}</ErrorMessage>
        </section>
      )}

      {extra}

      <div className="about">
        <SectionHeading>About</SectionHeading>
        {userName && (
          <ItemRow density="tight" title="Signed in as" trailing={<strong>{userName}</strong>} />
        )}
        <ItemRow
          density="tight"
          title="Meety Nexus"
          trailing={<strong className="version">{version}</strong>}
        />
        <ItemRow
          density="tight"
          title="Meety Nexus UI"
          trailing={<strong className="version">{uiVersion}</strong>}
        />
      </div>
    </Page>
  );
}

/** The settings page: the theme of this browser, the ringing of the account, and the version. */
export function SettingsPage({
  client,
  user,
  own,
  ringing,
  notifications,
  wakes,
  connected,
  theme,
  chooseTheme,
  display,
  chooseDisplay,
  extra,
}: {
  client: Client;
  user: Person | null;
  own: OwnAccount | null;
  ringing: Ringing | null;
  notifications: Notifications['permission'];
  wakes?: WakeState;
  connected: boolean;
  theme: Theme;
  chooseTheme: (theme: Theme) => void;
  display: Display;
  chooseDisplay: (change: Partial<Display>) => void;
  extra?: ReactNode;
}) {
  // Several changes may overlap: the last one counts.
  const { problem, run } = useLatest();
  const [version, setVersion] = useState('');
  useEffect(() => {
    const stop = new AbortController();
    client.version(stop.signal).then(
      (known) => !stop.signal.aborted && setVersion(known),
      () => undefined,
    );
    return () => stop.abort();
  }, [client]);

  return (
    <SettingsView
      theme={theme}
      onTheme={chooseTheme}
      display={display}
      onDisplay={chooseDisplay}
      ringing={ringing}
      canChange={connected}
      onRinging={(change) => void run(() => client.changeRinging(change))}
      onPreview={(tone) => void client.previewTone(tone)}
      notifications={notifications}
      onAllowNotifications={() => void client.allowNotifications()}
      wakes={wakes}
      messages={!!own?.features.messages}
      notifyMessages={own?.features.messages ? own.notifiesMessages : undefined}
      onNotifyMessages={(on) => void run(() => client.notifyMessages(on))}
      onWakes={(on) => void run(() => (on ? client.turnOnWakes() : client.turnOffWakes()))}
      problem={problem}
      userName={user?.displayName ?? null}
      version={version}
      account={own && <Account client={client} own={own} connected={connected} />}
      extra={extra}
    />
  );
}
