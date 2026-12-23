import { useEffect, useMemo, useState, type ReactNode } from 'react';
import {
  AvatarStack,
  Button,
  ChatLayout,
  EmptyState,
  ErrorMessage,
  IconButton,
  ListHeader,
} from '@meety-labs/ui';
import type { Client, Contact, ConversationsState } from '../app';
import { PaneHeader, TimelineView, type TimelineActions } from './Conversation';
import { ConversationLine } from './ConversationLine';
import { DirectDetails } from './DirectDetails';
import { GroupMembers } from './GroupMembers';
import { Icon } from './icons';
import { NewConversation } from './NewConversation';
import { PersonAvatar } from './PersonAvatar';
import { chatTitle, removedText } from './texts';
import { useAction } from './useAction';

/** What the middle shows; `members` are the details of a direct conversation, too. */
export type ShownChat = { mode: 'chat' | 'members'; id: string } | { mode: 'new' } | null;

/**
 * The conversations of the user: the list at the start, one of them in the middle (or its members,
 * or a new one), and a thread at the end. Holds what the page needs from the client and gives the
 * views only data and callbacks.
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
  filesOn,
}: {
  client: Client;
  me: string;
  state: ConversationsState;
  contacts: readonly Contact[] | null;
  connected: boolean;
  shown: ShownChat;
  onShow: (shown: ShownChat) => void;
  notices: ReactNode;
  /** The server takes files in messages. */
  filesOn: boolean;
}) {
  const openId = shown && shown.mode !== 'new' ? shown.id : null;
  useEffect(() => (openId ? client.openConversation(openId) : undefined), [client, openId]);
  useEffect(() => client.watchContacts(), [client]);
  /** The thread beside a conversation: it belongs to that conversation only. */
  const [threadOf, setThreadOf] = useState<{ chat: string; root: string } | null>(null);
  const root =
    threadOf && threadOf.chat === openId && shown?.mode === 'chat' ? threadOf.root : null;
  useEffect(() => (root ? client.openThread(root) : undefined), [client, root, openId]);
  const listing = useAction();
  const chat = state.open?.id === openId ? state.open : null;
  const details = chat?.details ?? null;
  const names = useMemo(
    () => new Map(details?.members.map(({ user }) => [user.id, user.displayName]) ?? []),
    [details],
  );
  const title = details ? chatTitle(details, me) : '';
  const closed =
    details?.kind === 'direct' && details.members.some(({ user }) => user.id !== me && user.removed)
      ? removedText
      : undefined;
  const thread = root && chat?.thread?.root === root ? chat.thread : null;
  const closeThread = () => setThreadOf(null);

  const actions = (inThread: boolean): TimelineActions => ({
    onOlder: () => client.olderMessages(inThread),
    onSend: (text) => client.sendMessage(text, inThread),
    onResend: (requestId) => client.resendMessage(requestId, inThread),
    onDiscard: (requestId) => client.discardMessage(requestId, inThread),
    onTyped: () => client.typed(inThread),
    onEdit: (messageId, revision, text, keep) =>
      client.editMessage(messageId, revision, text, keep, inThread),
    onAttachToEdit: filesOn ? (files) => client.attachToEdit(files, inThread) : undefined,
    onDetachFromEdit: (key) => client.detachFromEdit(key, inThread),
    onRetryFiles: (inEdit) => client.retryFiles(inThread, inEdit),
    onLeaveOutFiles: (inEdit) => client.leaveOutFailedFiles(inThread, inEdit),
    onEndEdit: () => client.endEdit(inThread),
    onDelete: client.deleteMessage,
    onReact: client.react,
    fileUrl: (attachmentId, inline) => client.attachmentUrl(openId ?? '', attachmentId, inline),
    onAttach: filesOn ? (files) => client.attachFiles(files, inThread) : undefined,
    onDetach: (key) => client.detachFile(key, inThread),
  });

  const main =
    shown === null ? (
      <EmptyState>Choose a conversation, or start a new one.</EmptyState>
    ) : shown.mode === 'new' ? (
      <div className="chatform">
        <NewConversation
          client={client}
          contacts={contacts}
          connected={connected}
          onBack={() => onShow(null)}
          onStarted={(id) => onShow({ mode: 'chat', id })}
        />
      </div>
    ) : shown.mode === 'members' && chat && details?.kind === 'direct' ? (
      <div className="chatform">
        <DirectDetails
          client={client}
          id={chat.id}
          details={details}
          me={me}
          connected={connected}
          onBack={() => onShow({ mode: 'chat', id: chat.id })}
          onGone={() => onShow(null)}
        />
      </div>
    ) : shown.mode === 'members' && chat && details ? (
      <div className="chatform">
        <GroupMembers
          client={client}
          chat={chat}
          details={details}
          me={me}
          contacts={contacts}
          connected={connected}
          onBack={() => onShow({ mode: 'chat', id: chat.id })}
          onLeft={() => onShow(null)}
        />
      </div>
    ) : chat ? (
      <TimelineView
        label={title || 'Conversation'}
        header={
          <PaneHeader title={title} onBack={() => onShow(null)} backLabel="Back to conversations">
            {details?.kind === 'group' && (
              <Button onClick={() => onShow({ mode: 'members', id: chat.id })}>
                <span className="members">
                  <AvatarStack more={Math.max(0, details.members.length - 3)}>
                    {details.members.slice(0, 3).map(({ user }) => (
                      <PersonAvatar key={user.id} person={user} size="small" shape="round" />
                    ))}
                  </AvatarStack>
                  {`Members (${details.members.length})`}
                </span>
              </Button>
            )}
            {details?.kind === 'direct' && (
              <IconButton
                label="Conversation details"
                icon={<Icon name="info" />}
                onClick={() => onShow({ mode: 'members', id: chat.id })}
              />
            )}
          </PaneHeader>
        }
        timeline={chat}
        me={me}
        names={names}
        connected={connected}
        placeholder={title ? `Message ${title}` : 'Message'}
        onOpenThread={(message) => setThreadOf({ chat: chat.id, root: message })}
        closed={closed}
        actions={actions(false)}
      />
    ) : (
      <EmptyState>Loading…</EmptyState>
    );

  return (
    <ChatLayout
      top={notices}
      shown={shown === null ? 'sidebar' : thread ? 'side' : 'main'}
      sidebarLabel="Conversations"
      sidebar={
        <>
          <div className="listhead">
            <ListHeader count={state.unread > 0 ? `${state.unread} unread` : undefined}>
              Messages
            </ListHeader>
            <IconButton
              label="New conversation"
              icon={<Icon name="plus" />}
              onClick={() => onShow({ mode: 'new' })}
            />
          </div>
          {!state.list && <EmptyState>Loading…</EmptyState>}
          {state.list?.length === 0 && <EmptyState>No conversations yet.</EmptyState>}
          {state.list && state.list.length > 0 && (
            <ul className="conversations">
              {state.list.map((item) => (
                <li key={item.id}>
                  <ConversationLine
                    item={item}
                    me={me}
                    selected={item.id === openId}
                    onSelect={() => onShow({ mode: 'chat', id: item.id })}
                  />
                </li>
              ))}
            </ul>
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
        </>
      }
      main={main}
      sideLabel="Thread"
      side={
        thread &&
        chat && (
          <TimelineView
            label="Thread"
            thread
            header={
              <PaneHeader title="Thread" subtitle={title}>
                <IconButton
                  label="Close thread"
                  icon={<Icon name="close" />}
                  onClick={closeThread}
                />
              </PaneHeader>
            }
            timeline={thread}
            me={me}
            names={names}
            connected={connected}
            placeholder="Reply…"
            closed={closed}
            actions={actions(true)}
          />
        )
      }
    />
  );
}
