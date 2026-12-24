import { useEffect, useState, useSyncExternalStore, type ReactNode } from 'react';
import {
  AppShell,
  Avatar,
  Banner,
  Button,
  ButtonLink,
  IconButton,
  NavItem,
  NavRail,
  Status,
  TopBar,
  ZoomScope,
} from '@meety-labs/ui';
import { isOver, type Call, type Client, type ClientState } from '../app';
import { AnotherDevice } from './AnotherDevice';
import { CallPanel } from './CallCard';
import type { Shown } from './Contacts';
import { pictureAddress } from './contactView';
import { ContactsPage } from './ContactsPage';
import { DevicesPage } from './Devices';
import { HistoryPage } from './History';
import { Icon, type IconName } from './icons';
import { MessagesPage, type ShownChat } from './Messages';
import { NewMeeting } from './NewMeeting';
import { SettingsPage } from './Settings';
import { SignIn } from './SignIn';
import { useDisplay, type Display } from './display';
import { useTheme, type Theme } from './theme';
import { useCallControls, type CallControls } from './useCallControls';

const pages = ['contacts', 'messages', 'history', 'devices', 'settings'] as const;
type Page = (typeof pages)[number];
const pageNames: Record<Page, string> = {
  contacts: 'Contacts',
  messages: 'Messages',
  history: 'History',
  devices: 'Devices',
  settings: 'Settings',
};
const pageIcons: Record<Page, IconName> = {
  contacts: 'users',
  messages: 'messages',
  history: 'history',
  devices: 'devices',
  settings: 'settings',
};

/** `extraSettings`: settings of the program that shows the client, on the Settings page. */
export function App({ client, extraSettings }: { client: Client; extraSettings?: ReactNode }) {
  const state = useSyncExternalStore(client.subscribe, client.getState);
  const { account, offeredCode, user, connected, call, doubtful, link, history } = state;
  const { theme, shown, choose } = useTheme();
  const { display, zoom, choose: chooseDisplay } = useDisplay();
  useEffect(() => client.start(), [client]);

  const unanswered =
    call?.role === 'recipient' && ['connecting', 'notified', 'ringing'].includes(call.state);
  const { becomesMeeting } = client;
  const calling = unanswered && !doubtful && !becomesMeeting;
  const news = history.unseen + state.conversations.unread;
  const missed = news > 0 ? `(${news}) ` : '';
  const title = calling ? `${call.otherUser.displayName} is calling` : `${missed}Meety Nexus`;

  const topBar = (
    <TopBar
      brand={
        <h1 className="brand">
          <img
            className="logo"
            src={`/branding/meety-nexus-logo-${shown}.svg`}
            alt="Meety Nexus"
            width="745"
            height="145"
          />
        </h1>
      }
    >
      {account === 'signedIn' && !becomesMeeting && (
        <Status tone={connected ? 'positive' : 'danger'}>
          {connected ? 'Connected' : 'Not connected'}
        </Status>
      )}
      {!becomesMeeting && (
        <IconButton
          label={shown === 'dark' ? 'Light theme' : 'Dark theme'}
          icon={<Icon name={shown === 'dark' ? 'sun' : 'moon'} />}
          onClick={() => choose(shown === 'dark' ? 'light' : 'dark')}
        />
      )}
    </TopBar>
  );

  // Around both, so that a change of the display size keeps everything mounted.
  return (
    <ZoomScope zoom={zoom}>
      {account !== 'signedIn' || becomesMeeting ? (
        <AppShell header={topBar}>
          <title>{title}</title>
          <div className="center">
            {account === 'checking' && !state.checkFailed && <p role="status">Connecting…</p>}
            {account === 'checking' && state.checkFailed && (
              <div role="alert">
                <p>No answer from Nexus.</p>
                <Button onClick={client.checkAgain}>Try again</Button>
              </div>
            )}
            {account === 'signedOut' && (
              <SignIn key={offeredCode} client={client} offeredCode={offeredCode} />
            )}
            {account === 'signedIn' && (!call || unanswered) && <p>Starting the call…</p>}
            {account === 'signedIn' && call && !unanswered && (
              <LoneCall
                client={client}
                call={call}
                doubtful={doubtful}
                link={link}
                connected={connected}
              />
            )}
          </div>
        </AppShell>
      ) : (
        // Everything the user chose here belongs to this account: a new account starts afresh.
        <Workspace
          key={user?.id ?? ''}
          client={client}
          state={state}
          topBar={topBar}
          title={title}
          calling={calling}
          theme={theme}
          chooseTheme={choose}
          display={display}
          chooseDisplay={chooseDisplay}
          extraSettings={extraSettings}
        />
      )}
    </ZoomScope>
  );
}

/** The pages of a signed-in user. Their state lives as long as the account is signed in here. */
function Workspace({
  client,
  state,
  topBar,
  title,
  calling,
  theme,
  chooseTheme,
  display,
  chooseDisplay,
  extraSettings,
}: {
  client: Client;
  state: ClientState;
  topBar: ReactNode;
  title: string;
  calling: boolean;
  theme: Theme;
  chooseTheme: (theme: Theme) => void;
  display: Display;
  chooseDisplay: (change: Partial<Display>) => void;
  extraSettings?: ReactNode;
}) {
  const { offeredCode, user, own, connected, newVersion, call, doubtful, link, history } = state;
  const { conversations, alsoElsewhere, meetingFull, joinsHere } = state;
  useEffect(() => client.watchOwn(), [client]);
  const messagesOn = !!own?.features.messages;
  // The unread messages count also on the other pages.
  useEffect(() => (messagesOn ? client.watchConversations() : undefined), [client, messagesOn]);
  const [chat, setChat] = useState<ShownChat>(null);
  const { ringing, silenced, soundBlocked } = state;
  const [chosenPage, setPage] = useState<Page>('contacts');
  // Where the server stops offering messages, they go.
  const page = chosenPage === 'messages' && !messagesOn ? 'contacts' : chosenPage;
  /** Whom the user has chosen, and during which call: a new call takes the details. */
  const [chosen, setChosen] = useState<{ person: Shown | null; during: string | null }>({
    person: null,
    during: null,
  });
  /** Where list and details do not fit beside each other: the details are shown. */
  const [details, setDetails] = useState(false);
  const free = connected && (!call || isOver(call));
  const controls = useCallControls(client);

  // The call is on the page now, in the details or in the corner: that is what the report says.
  // Also after the system has shown it: the caller learns that the app rings now.
  const incoming =
    call?.role === 'recipient' && ['connecting', 'notified'].includes(call.state) && !doubtful;
  const incomingId = incoming ? call.id : null;
  useEffect(() => (incomingId ? client.present(incomingId) : undefined), [client, incomingId]);

  // The present call is shown once: in the details of its person, or above everything else.
  const onContacts = page === 'contacts';
  const callInDetails =
    onContacts && !!call && (chosen.during !== call.id || chosen.person?.id === call.otherUser.id);
  const callCard = (floating: boolean): ReactNode =>
    call && (
      <CallPanel
        call={call}
        doubtful={doubtful}
        connected={connected}
        rings={calling && !!ringing?.sound && !soundBlocked && silenced !== call.id}
        floating={floating}
        meeting={<MeetingLink link={link} />}
        alsoElsewhere={alsoElsewhere}
        meetingFull={meetingFull}
        joinsHere={joinsHere === call.id}
        onJoinHere={() => client.joinHere(call.id)}
        anotherDevice={
          <AnotherDevice
            key={call.id}
            ask={() => client.linkForAnotherDevice(call.id)}
            copy={client.copy}
          />
        }
        controls={controls}
      />
    );
  const detailPerson: Shown | null = callInDetails ? call.otherUser : chosen.person;
  const go = (next: Page) => {
    setPage(next);
    setDetails(false);
  };
  const badgeOf = (name: Page) =>
    name === 'history' ? history.unseen : name === 'messages' ? conversations.unread : 0;
  const labelOf = (name: Page) => {
    const count = badgeOf(name);
    if (count === 0) return undefined;
    return name === 'history' ? `History, ${count} missed` : `Messages, ${count} unread`;
  };
  // A click on a notification of new messages.
  useEffect(
    () =>
      client.onOpenConversation((id) => {
        setChat({ mode: 'chat', id });
        setPage('messages');
        setDetails(false);
      }),
    [client],
  );
  /** From a contact: the one conversation with them. */
  const message = async (personId: string) => {
    const id = await client.openDirect(personId);
    setChat({ mode: 'chat', id });
    go('messages');
  };

  const notices = (
    <div className="notices">
      {!connected && (
        <Banner>
          <p>Not connected. You cannot be called.</p>
        </Banner>
      )}
      {soundBlocked && ringing?.sound && (
        <Banner tone="info">
          <Button onClick={() => void client.allowSound()}>Turn on sound</Button>
          Otherwise calls do not ring here.
        </Banner>
      )}
      {newVersion && free && (
        <Banner tone="info">
          <Button onClick={client.reload}>Reload</Button>
          Nexus has been updated.
        </Banner>
      )}
      {offeredCode && (
        <Banner tone="info" label="Code">
          <p>
            This browser is signed in already. To use the code from the link, sign out under
            “Devices”.
          </p>
          <Button onClick={client.dropCode}>Close</Button>
        </Banner>
      )}
    </div>
  );

  return (
    <AppShell
      header={topBar}
      navigation={
        <NavRail
          label="Pages"
          footer={
            user && (
              <Avatar
                name={user.displayName}
                toneKey="accent"
                shape="round"
                size="small"
                title={user.displayName}
                picture={pictureAddress(user.id, user.picture)}
              />
            )
          }
        >
          {pages
            .filter((name) => name !== 'messages' || messagesOn)
            .map((name) => (
              <NavItem
                key={name}
                icon={<Icon name={pageIcons[name]} />}
                label={pageNames[name]}
                current={name === page}
                end={name === 'settings'}
                badge={badgeOf(name) || undefined}
                aria-label={labelOf(name)}
                onClick={() => go(name)}
              />
            ))}
        </NavRail>
      }
    >
      <title>{title}</title>
      {onContacts ? (
        <ContactsPage
          client={client}
          contacts={state.contacts}
          online={state.online}
          newMeeting={
            own?.features.meetings && <NewMeeting client={client} connected={connected} own={own} />
          }
          history={history}
          connected={connected}
          free={free}
          person={detailPerson}
          showDetail={details || callInDetails}
          onSelect={(person) => {
            setChosen({ person, during: call?.id ?? null });
            setDetails(true);
          }}
          onBack={() => {
            setDetails(false);
            setChosen({ person: null, during: call?.id ?? null });
          }}
          call={callInDetails ? callCard(false) : null}
          notices={notices}
          onMessage={messagesOn ? message : undefined}
        />
      ) : page === 'messages' && user ? (
        <MessagesPage
          client={client}
          me={user.id}
          state={conversations}
          contacts={state.contacts}
          connected={connected}
          shown={chat}
          onShow={setChat}
          notices={notices}
          filesOn={!!state.own?.features.attachments}
        />
      ) : (
        <div className="stage">
          {notices}
          {page === 'history' && (
            <HistoryPage client={client} history={history} free={free} connected={connected} />
          )}
          {page === 'devices' && (
            <DevicesPage client={client} devices={state.devices} connected={connected} />
          )}
          {page === 'settings' && (
            <SettingsPage
              client={client}
              user={user}
              own={own}
              ringing={ringing}
              notifications={state.notifications}
              wakes={state.wakes}
              connected={connected}
              theme={theme}
              chooseTheme={chooseTheme}
              display={display}
              chooseDisplay={chooseDisplay}
              extra={extraSettings}
            />
          )}
        </div>
      )}
      {!callInDetails && callCard(true)}
    </AppShell>
  );
}

/** The meeting opens in a page of its own; the address goes nowhere else. */
function MeetingLink({ link }: { link: string | null }) {
  return link ? (
    <ButtonLink
      variant="primary"
      href={link}
      target="_blank"
      rel="noopener noreferrer"
      icon={<Icon name="external" />}
    >
      Open meeting
    </ButtonLink>
  ) : (
    <p>Getting the link…</p>
  );
}

/** A call outside the signed-in pages: while this page becomes the meeting page. */
function LoneCall({
  client,
  call,
  doubtful,
  link,
  connected,
}: {
  client: Client;
  call: Call;
  doubtful: boolean;
  link: string | null;
  connected: boolean;
}) {
  const controls: CallControls = useCallControls(client);
  return (
    <CallPanel
      call={call}
      doubtful={doubtful}
      connected={connected}
      rings={false}
      meeting={<MeetingLink link={link} />}
      controls={controls}
    />
  );
}
