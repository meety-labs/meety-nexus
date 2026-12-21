import { useEffect, useState, type ReactNode } from 'react';
import {
  Avatar,
  Button,
  EmptyState,
  ErrorMessage,
  IconButton,
  InlineConfirm,
  ListHeader,
  PersonList,
  PersonRow,
  SearchField,
  SplitView,
  Switch,
  Tag,
  TextField,
} from '@meety-labs/ui';
import type {
  ChatState,
  Client,
  Contact,
  ConversationDetails,
  ConversationsState,
  ConversationSummary,
  Person,
} from '../app';
import { ConversationView } from './Conversation';
import { Icon } from './icons';
import { PersonAvatar } from './PersonAvatar';
import { conversationTitle, whenText } from './texts';
import { useAction } from './useAction';
import { useContactSearch } from './useContactSearch';

/** What the details show. */
export type ShownChat = { mode: 'chat' | 'members'; id: string } | { mode: 'new' } | null;

/**
 * The conversations of the user: the list, and one of them, its members, or a new one. Holds what
 * the page needs from the client and gives the views only data and callbacks.
 */
export function MessagesPage({
  client,
  me,
  state,
  contacts,
  connected,
  shown,
  onShow,
  notices,
}: {
  client: Client;
  me: string;
  state: ConversationsState;
  contacts: readonly Contact[] | null;
  connected: boolean;
  shown: ShownChat;
  onShow: (shown: ShownChat) => void;
  notices: ReactNode;
}) {
  const openId = shown && shown.mode !== 'new' ? shown.id : null;
  useEffect(() => (openId ? client.openConversation(openId) : undefined), [client, openId]);
  useEffect(() => client.watchContacts(), [client]);
  const listing = useAction();
  const chat = state.open?.id === openId ? state.open : null;

  return (
    <SplitView
      top={notices}
      showDetail={shown !== null}
      listLabelledBy="conversations"
      list={
        <div className="list">
          <div className="listhead">
            <ListHeader count={state.unread > 0 ? `${state.unread} unread` : undefined}>
              <span id="conversations">Messages</span>
            </ListHeader>
            <Button
              variant="primary"
              icon={<Icon name="plus" />}
              onClick={() => onShow({ mode: 'new' })}
            >
              New
            </Button>
          </div>
          {!state.list && <EmptyState>Loading…</EmptyState>}
          {state.list?.length === 0 && <EmptyState>No conversations yet.</EmptyState>}
          {state.list && state.list.length > 0 && (
            <PersonList label="Conversations">
              {state.list.map((item) => (
                <ConversationRow
                  key={item.id}
                  item={item}
                  me={me}
                  selected={item.id === openId}
                  onSelect={() => onShow({ mode: 'chat', id: item.id })}
                />
              ))}
            </PersonList>
          )}
          {state.more && (
            <Button
              disabled={listing.busy}
              onClick={() => void listing.run(client.moreConversations)}
            >
              Show more
            </Button>
          )}
          <ErrorMessage>{listing.problem}</ErrorMessage>
        </div>
      }
      detailLabel="Conversation"
      detail={
        <div className="detail">
          {shown === null && <EmptyState>Choose a conversation.</EmptyState>}
          {shown?.mode === 'new' && (
            <NewConversation
              client={client}
              contacts={contacts}
              connected={connected}
              onBack={() => onShow(null)}
              onStarted={(id) => onShow({ mode: 'chat', id })}
            />
          )}
          {shown?.mode === 'chat' && chat && (
            <ConversationView
              chat={chat}
              me={me}
              connected={connected}
              onBack={() => onShow(null)}
              onMembers={() => onShow({ mode: 'members', id: chat.id })}
              onOlder={client.olderMessages}
              onSend={client.sendMessage}
              onResend={client.resendMessage}
              onDiscard={client.discardMessage}
              onEdit={client.editMessage}
              onDelete={client.deleteMessage}
            />
          )}
          {shown?.mode === 'members' && chat?.details && (
            <Members
              client={client}
              chat={chat}
              details={chat.details}
              me={me}
              contacts={contacts}
              connected={connected}
              onBack={() => onShow({ mode: 'chat', id: chat.id })}
              onLeft={() => onShow(null)}
            />
          )}
        </div>
      }
    />
  );
}

function ConversationRow({
  item,
  me,
  selected,
  onSelect,
}: {
  item: ConversationSummary;
  me: string;
  selected: boolean;
  onSelect: () => void;
}) {
  const { name, others, members, last, unread, kind } = item;
  const title = conversationTitle(name ?? null, others, members);
  const preview = !last
    ? 'No messages yet.'
    : last.deletedAt
      ? 'Deleted'
      : `${last.author?.id === me ? 'You: ' : kind === 'group' && last.author ? `${last.author.displayName}: ` : ''}${last.kind === 'text' ? (last.text ?? '') : 'Not supported here.'}`;
  const [other] = others;
  return (
    <PersonRow
      title={title}
      subtitle={preview}
      selected={selected}
      onSelect={onSelect}
      selectLabel={unread > 0 ? `${title}, ${unread} unread` : title}
      avatar={
        kind === 'direct' && other ? (
          <PersonAvatar person={other} size="compact" />
        ) : (
          <Avatar name={title} toneKey={item.id} size="compact" />
        )
      }
      actions={
        <span className="rowend">
          {last && (
            <time className="time" dateTime={last.createdAt}>
              {whenText(last.createdAt)}
            </time>
          )}
          {unread > 0 && (
            <span className="unread" aria-hidden="true">
              {unread >= 99 ? '99+' : unread}
            </span>
          )}
        </span>
      }
    />
  );
}

/** One person: a conversation of two. More people, or a name: a group. */
function NewConversation({
  client,
  contacts,
  connected,
  onBack,
  onStarted,
}: {
  client: Client;
  contacts: readonly Contact[] | null;
  connected: boolean;
  onBack: () => void;
  onStarted: (id: string) => void;
}) {
  const [chosen, setChosen] = useState<readonly Person[]>([]);
  const [name, setName] = useState('');
  const [allHistory, setAllHistory] = useState(false);
  const starting = useAction();
  const group = chosen.length > 1 || name.trim() !== '';
  const start = () =>
    void starting.run(async () => {
      const ids = chosen.map(({ id }) => id);
      const [first] = ids;
      const id =
        group || !first
          ? await client.createGroup(name, ids, allHistory ? 'all' : 'joined')
          : await client.openDirect(first);
      onStarted(id);
    });

  return (
    <div className="newchat">
      <div className="header">
        <span className="back">
          <IconButton label="Back to conversations" icon={<Icon name="back" />} onClick={onBack} />
        </span>
        <h2 className="chattitle">New conversation</h2>
      </div>
      <PeoplePicker
        client={client}
        contacts={contacts}
        chosen={chosen}
        onChoose={(person) => setChosen([...chosen, person])}
        onDrop={(id) => setChosen(chosen.filter((person) => person.id !== id))}
      />
      <TextField
        label="Group name (optional)"
        value={name}
        maxLength={64}
        onChange={(event) => setName(event.target.value)}
      />
      {group && (
        <label className="switchline">
          <Switch checked={allHistory} onChange={(event) => setAllHistory(event.target.checked)} />
          New members see earlier messages
        </label>
      )}
      <ErrorMessage>{starting.problem}</ErrorMessage>
      <div className="actions start">
        <Button
          variant="primary"
          disabled={!connected || starting.busy || (chosen.length === 0 && !group)}
          onClick={start}
        >
          Start
        </Button>
      </div>
    </div>
  );
}

/** Saved contacts, or people found by name. */
function PeoplePicker({
  client,
  contacts,
  chosen,
  onChoose,
  onDrop,
  label = 'Add people',
}: {
  client: Client;
  contacts: readonly Contact[] | null;
  /** Already chosen: they are not offered again. */
  chosen: readonly Pick<Person, 'id' | 'displayName' | 'picture'>[];
  onChoose: (person: Person) => void;
  /** Without it the chosen ones are not shown. */
  onDrop?: (id: string) => void;
  label?: string;
}) {
  const [text, setText] = useState('');
  const search = useContactSearch(text, client.search);
  const taken = new Set(chosen.map(({ id }) => id));
  const offered: readonly Person[] =
    search.status === 'found'
      ? search.people
      : search.status === 'searching'
        ? (search.earlier ?? [])
        : (contacts ?? []);
  const free = offered.filter(({ id }) => !taken.has(id));
  return (
    <div className="picker">
      {onDrop && chosen.length > 0 && (
        <ul className="chosen" aria-label="Chosen">
          {chosen.map((person) => (
            <li key={person.id}>
              <Tag>{person.displayName}</Tag>
              <IconButton
                label={`Remove ${person.displayName}`}
                icon={<Icon name="close" />}
                onClick={() => onDrop(person.id)}
              />
            </li>
          ))}
        </ul>
      )}
      <SearchField
        label={label}
        icon={<Icon name="search" />}
        placeholder="Find people…"
        value={text}
        onChange={(event) => setText(event.target.value)}
      />
      <ErrorMessage>{search.status === 'failed' ? search.problem : ''}</ErrorMessage>
      {search.status === 'found' && free.length === 0 && <EmptyState>Nobody found</EmptyState>}
      {free.length > 0 && (
        <PersonList label={search.status === 'off' ? 'Saved contacts' : 'Found'}>
          {free.slice(0, 20).map((person) => (
            <PersonRow
              key={person.id}
              title={person.displayName}
              subtitle={`@${person.loginName}`}
              avatar={<PersonAvatar person={person} size="compact" />}
              selectLabel={`Add ${person.displayName}`}
              onSelect={() => {
                onChoose(person);
                setText('');
              }}
            />
          ))}
        </PersonList>
      )}
    </div>
  );
}

/** Everybody sees the members; owners change them. */
function Members({
  client,
  chat,
  details,
  me,
  contacts,
  connected,
  onBack,
  onLeft,
}: {
  client: Client;
  chat: ChatState;
  details: ConversationDetails;
  me: string;
  contacts: readonly Contact[] | null;
  connected: boolean;
  onBack: () => void;
  onLeft: () => void;
}) {
  const { id } = chat;
  const owner = details.role === 'owner';
  const owners = details.members.filter(({ role }) => role === 'owner').length;
  const [name, setName] = useState(details.name ?? '');
  const [asking, setAsking] = useState<string | null>(null);
  const action = useAction();
  const canChange = connected && !action.busy;
  const others = details.members.filter(({ user }) => user.id !== me).map(({ user }) => user);
  const title = conversationTitle(details.name ?? null, others, details.members.length);

  return (
    <div className="members">
      <div className="header">
        <IconButton label="Back to the conversation" icon={<Icon name="back" />} onClick={onBack} />
        <h2 className="chattitle">{title}</h2>
      </div>
      {owner && (
        <form
          className="rename"
          onSubmit={(event) => {
            event.preventDefault();
            void action.run(() => client.changeConversation(id, { name: name.trim() }));
          }}
        >
          <TextField
            label="Group name"
            value={name}
            maxLength={64}
            onChange={(event) => setName(event.target.value)}
          />
          <Button type="submit" disabled={!canChange || name.trim() === (details.name ?? '')}>
            Save
          </Button>
        </form>
      )}
      <label className="switchline">
        <Switch
          checked={details.history === 'all'}
          disabled={!owner || !canChange}
          onChange={(event) =>
            void action.run(() =>
              client.changeConversation(id, { history: event.target.checked ? 'all' : 'joined' }),
            )
          }
        />
        New members see earlier messages
      </label>
      <ErrorMessage>{action.problem}</ErrorMessage>
      <ListHeader count={details.members.length}>Members</ListHeader>
      <PersonList label="Members">
        {details.members.map(({ user, role }) => {
          const mine = user.id === me;
          return (
            <PersonRow
              key={user.id}
              title={mine ? `${user.displayName} (you)` : user.displayName}
              subtitle={role === 'owner' ? <Tag>Owner</Tag> : undefined}
              avatar={<PersonAvatar person={user} size="compact" />}
              actions={
                owner &&
                !mine && (
                  <span className="actions start">
                    <Button
                      disabled={!canChange}
                      onClick={() =>
                        void action.run(() =>
                          client.setMemberRole(id, user.id, role === 'owner' ? 'member' : 'owner'),
                        )
                      }
                    >
                      {role === 'owner' ? 'Make member' : 'Make owner'}
                    </Button>
                    <Button
                      variant="danger"
                      disabled={!canChange}
                      onClick={() => void action.run(() => client.removeMember(id, user.id))}
                    >
                      Remove
                    </Button>
                  </span>
                )
              }
            />
          );
        })}
      </PersonList>
      {owner && (
        <PeoplePicker
          client={client}
          contacts={contacts}
          chosen={details.members.map(({ user }) => user)}
          onChoose={(person) => void action.run(() => client.addMembers(id, [person.id]))}
        />
      )}
      <div className="actions start">
        <Button variant="danger" hidden={asking === 'leave'} onClick={() => setAsking('leave')}>
          Leave
        </Button>
      </div>
      {asking === 'leave' && (
        <InlineConfirm
          label="Leave"
          confirmLabel="Leave"
          tone="danger"
          confirmDisabled={!canChange}
          onConfirm={() =>
            void action.run(async () => {
              await client.removeMember(id, me);
              onLeft();
            })
          }
          onCancel={() => setAsking(null)}
        >
          {details.members.length === 1
            ? 'The conversation is deleted with you.'
            : owner && owners === 1
              ? 'Another member becomes owner.'
              : 'You no longer see the messages.'}
        </InlineConfirm>
      )}
    </div>
  );
}
