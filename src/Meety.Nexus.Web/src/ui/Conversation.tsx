import { useState, type ReactNode } from 'react';
import {
  AddReactionIcon,
  Button,
  ChatPane,
  Composer,
  DayDivider,
  EmojiPicker,
  EmptyState,
  ErrorMessage,
  IconButton,
  InlineConfirm,
  MessageAction,
  MessageRow,
  ReactionBar,
  ThreadSummary,
  TypingIndicator,
} from '@meety-labs/ui';
import type { ChatMessage, TimelineState } from '../app';
import { Icon } from './icons';
import { LinkedText } from './LinkedText';
import { PersonAvatar } from './PersonAvatar';
import {
  clockText,
  dayText,
  refusalText,
  repliesText,
  sameDay,
  typingText,
  whenText,
  reactionText,
} from './texts';
import { useAction } from './useAction';

/** As the server allows. */
export const longestMessage = 4000;

/** Messages of one author within this time are shown as one block. */
const together = 5 * 60_000;

/** What a timeline view needs to change messages; the same for a conversation and a thread. */
export interface TimelineActions {
  onOlder: () => Promise<void>;
  onSend: (text: string) => void;
  onResend: (requestId: string) => void;
  onDiscard: (requestId: string) => void;
  onTyped: () => void;
  onEdit: (messageId: string, text: string) => Promise<void>;
  onDelete: (messageId: string) => Promise<void>;
  onReact: (messageId: string, emoji: string, on: boolean) => Promise<void>;
}

type MessageMode = 'edit' | 'delete' | 'react';

/**
 * The messages of a conversation or of a thread, with a composer at the bottom. It shows only what
 * it is given, so a page of its own can show it as well, beside a meeting.
 */
export function TimelineView({
  label,
  header,
  timeline,
  me,
  names,
  connected,
  placeholder,
  onOpenThread,
  thread = false,
  actions,
}: {
  /** The accessible name, such as the name of the conversation. */
  label: string;
  header: ReactNode;
  timeline: TimelineState;
  /** The ID of the own user. */
  me: string;
  /** Display names of the members, by ID: for who is typing. */
  names: ReadonlyMap<string, string>;
  connected: boolean;
  placeholder: string;
  /** In a conversation: opens the thread of a message. */
  onOpenThread?: (messageId: string) => void;
  /** A thread: its first message is the one it answers. */
  thread?: boolean;
  actions: TimelineActions;
}) {
  const { messages, outbox, loaded, gone, older, typing } = timeline;
  const [open, setOpen] = useState<{ id: string; mode: MessageMode } | null>(null);
  const reacting = useAction();
  const [reactedOn, setReactedOn] = useState<string | null>(null);
  const loading = useAction();
  const changing = useAction();
  const typingNames = typing.map((id) => names.get(id) ?? 'Somebody');
  const last = messages.at(-1);
  const lastOwn = outbox.at(-1)?.requestId ?? null;

  const rows: ReactNode[] = [];
  messages.forEach((message, index) => {
    const before = index > 0 ? messages[index - 1] : undefined;
    if ((!before || !sameDay(before.createdAt, message.createdAt)) && !(thread && index > 0)) {
      rows.push(<DayDivider key={`day-${message.id}`}>{dayText(message.createdAt)}</DayDivider>);
    }
    const continued =
      !!before &&
      !(thread && index === 1) &&
      !!message.author &&
      before.author?.id === message.author.id &&
      sameDay(before.createdAt, message.createdAt) &&
      Date.parse(message.createdAt) - Date.parse(before.createdAt) < together;
    rows.push(
      <Message
        key={message.id}
        message={message}
        me={me}
        continued={continued}
        open={open?.id === message.id ? open.mode : null}
        onOpen={(mode) => setOpen(mode ? { id: message.id, mode } : null)}
        canChange={connected && !changing.busy}
        onEdit={(text) =>
          void changing.run(async () => {
            await actions.onEdit(message.id, text);
            setOpen(null);
          })
        }
        onDelete={() =>
          void changing.run(async () => {
            await actions.onDelete(message.id);
            setOpen(null);
          })
        }
        problem={
          (open?.id === message.id ? changing.problem : '') ||
          (reactedOn === message.id ? reacting.problem : '')
        }
        names={names}
        canReact={connected && !reacting.busy}
        onReact={(emoji, on) => {
          setReactedOn(message.id);
          if (open?.mode === 'react') setOpen(null);
          void reacting.run(() => actions.onReact(message.id, emoji, on));
        }}
        onOpenThread={onOpenThread && !thread ? () => onOpenThread(message.id) : undefined}
      />,
    );
    if (thread && index === 0) {
      const count = messages.length - 1 + outbox.length;
      rows.push(
        <DayDivider key="replies">{count > 0 ? repliesText(count) : 'No replies yet'}</DayDivider>,
      );
    }
  });

  return (
    <ChatPane
      label={label}
      header={header}
      endKey={lastOwn ?? last?.id ?? null}
      ownNews={lastOwn !== null}
      start={!!thread}
      footer={
        loaded &&
        !gone && (
          <>
            <Composer
              label={thread ? 'Reply' : 'New message'}
              placeholder={placeholder}
              maxLength={longestMessage}
              onSend={actions.onSend}
              onTyping={actions.onTyped}
            />
            <TypingIndicator>{typingText(typingNames)}</TypingIndicator>
          </>
        )
      }
    >
      {!loaded && <EmptyState>Loading…</EmptyState>}
      {gone && (
        <EmptyState>
          {thread ? 'This message is gone.' : 'You are not in this conversation.'}
        </EmptyState>
      )}
      {loaded && !gone && (
        <>
          {older && (
            <div className="older">
              <Button disabled={loading.busy} onClick={() => void loading.run(actions.onOlder)}>
                Show older
              </Button>
            </div>
          )}
          <ErrorMessage>{loading.problem}</ErrorMessage>
          {messages.length === 0 && outbox.length === 0 && (
            <p className="small chatempty">No messages yet. Say hello.</p>
          )}
          {rows}
          {outbox.map(({ requestId, text, refused }) => (
            <MessageRow
              key={requestId}
              author="You"
              time={refused === null ? 'Sending…' : 'Not sent'}
              dateTime=""
              pending
              footer={
                refused !== null && (
                  <>
                    <ErrorMessage>{`Not sent. ${refusalText(refused)}`}</ErrorMessage>
                    <span className="actions start">
                      <Button onClick={() => actions.onResend(requestId)}>Send again</Button>
                      <Button onClick={() => actions.onDiscard(requestId)}>Discard</Button>
                    </span>
                  </>
                )
              }
            >
              {text}
            </MessageRow>
          ))}
        </>
      )}
    </ChatPane>
  );
}

function Message({
  message,
  me,
  continued,
  open,
  onOpen,
  canChange,
  onEdit,
  onDelete,
  problem,
  names,
  canReact,
  onReact,
  onOpenThread,
}: {
  message: ChatMessage;
  me: string;
  continued: boolean;
  open: MessageMode | null;
  onOpen: (mode: MessageMode | null) => void;
  canChange: boolean;
  onEdit: (text: string) => void;
  onDelete: () => void;
  problem: string;
  /** Display names of the members, by ID: for who reacted. */
  names: ReadonlyMap<string, string>;
  canReact: boolean;
  onReact: (emoji: string, on: boolean) => void;
  onOpenThread?: (() => void) | undefined;
}) {
  const { author, kind, text, createdAt, editedAt, deletedAt, replies, lastReplyAt, reactions } =
    message;
  const deleted = !!deletedAt;
  const known = kind === 'text';
  const own = !!author && author.id === me;
  const changeable = own && known && !deleted;
  const name = author?.displayName ?? 'Former user';
  const replyable = !!onOpenThread && !deleted;
  const reactable = known && !deleted;
  const toggle = (emoji: string) =>
    onReact(emoji, !reactions.some((reaction) => reaction.emoji === emoji && reaction.mine));

  return (
    <MessageRow
      author={name}
      avatar={
        author ? (
          <PersonAvatar person={author} size="compact" />
        ) : (
          <span className="formeruser" aria-hidden="true" />
        )
      }
      time={clockText(createdAt)}
      dateTime={createdAt}
      continued={continued}
      note={editedAt && !deleted ? '(edited)' : undefined}
      actions={
        (open === null || open === 'react') &&
        (replyable || changeable || reactable) && (
          <>
            {reactable && (
              <MessageAction
                label="Add reaction"
                icon={<AddReactionIcon />}
                disabled={!canReact}
                onClick={() => onOpen(open === 'react' ? null : 'react')}
              />
            )}
            {replyable && (
              <MessageAction
                label="Reply in thread"
                icon={<Icon name="reply" />}
                onClick={onOpenThread}
              />
            )}
            {changeable && (
              <>
                <MessageAction
                  label="Edit"
                  icon={<Icon name="edit" />}
                  disabled={!canChange}
                  onClick={() => onOpen('edit')}
                />
                <MessageAction
                  label="Delete"
                  icon={<Icon name="delete" />}
                  tone="danger"
                  disabled={!canChange}
                  onClick={() => onOpen('delete')}
                />
              </>
            )}
          </>
        )
      }
      overlay={
        open === 'react' && (
          <EmojiPicker
            onPick={(emoji) => {
              onOpen(null);
              toggle(emoji);
            }}
            onClose={() => onOpen(null)}
          />
        )
      }
      footer={
        <>
          {reactable && (
            <ReactionBar
              reactions={reactions.map(({ emoji, count, mine, users }) => ({
                emoji,
                count,
                mine,
                label: reactionText(
                  emoji,
                  users.map((id) => (id === me ? 'You' : (names.get(id) ?? 'Former member'))),
                  count,
                ),
              }))}
              disabled={!canReact}
              onToggle={toggle}
              onAdd={() => onOpen('react')}
            />
          )}
          {onOpenThread && (replies ?? 0) > 0 && (
            <ThreadSummary
              replies={repliesText(replies ?? 0)}
              last={lastReplyAt ? `Last reply ${whenText(lastReplyAt)}` : undefined}
              onOpen={onOpenThread}
            />
          )}
          {open === 'delete' && (
            <InlineConfirm
              label="Delete message"
              confirmLabel="Delete"
              tone="danger"
              confirmDisabled={!canChange}
              onConfirm={onDelete}
              onCancel={() => onOpen(null)}
            >
              Delete this message for everybody?
            </InlineConfirm>
          )}
          <ErrorMessage>{problem}</ErrorMessage>
        </>
      }
    >
      {open === 'edit' ? (
        <EditForm
          text={text ?? ''}
          canSave={canChange}
          onSave={onEdit}
          onCancel={() => onOpen(null)}
        />
      ) : (
        <span className={deleted || !known ? 'gone' : undefined}>
          {deleted ? (
            'This message was deleted.'
          ) : known ? (
            <LinkedText text={text ?? ''} />
          ) : (
            'Not supported here.'
          )}
        </span>
      )}
    </MessageRow>
  );
}

/** Enter saves, Escape cancels. */
function EditForm({
  text,
  canSave,
  onSave,
  onCancel,
}: {
  text: string;
  canSave: boolean;
  onSave: (text: string) => void;
  onCancel: () => void;
}) {
  const [draft, setDraft] = useState(text);
  const save = () => {
    if (draft.trim() && canSave) onSave(draft);
  };
  return (
    <form
      className="edit"
      onSubmit={(event) => {
        event.preventDefault();
        save();
      }}
    >
      <textarea
        aria-label="Message"
        value={draft}
        maxLength={longestMessage}
        // The user has just asked to change it.
        autoFocus
        onChange={(event) => setDraft(event.target.value)}
        onKeyDown={(event) => {
          if (event.key === 'Escape') onCancel();
          if (event.key === 'Enter' && !event.shiftKey && !event.nativeEvent.isComposing) {
            event.preventDefault();
            save();
          }
        }}
      />
      <span className="actions start">
        <Button onClick={onCancel}>Cancel</Button>
        <Button type="submit" variant="primary" disabled={!canSave || !draft.trim()}>
          Save
        </Button>
      </span>
    </form>
  );
}

/** The header of a pane: back where panes do not fit beside each other, a title, and more. */
export function PaneHeader({
  title,
  subtitle,
  onBack,
  backLabel = 'Back',
  children,
}: {
  title: ReactNode;
  subtitle?: ReactNode;
  onBack?: () => void;
  backLabel?: string;
  children?: ReactNode;
}) {
  return (
    <>
      {onBack && (
        <span className="back">
          <IconButton label={backLabel} icon={<Icon name="back" />} onClick={onBack} />
        </span>
      )}
      <span className="panetitle">
        <h2>{title}</h2>
        {subtitle && <span className="small">{subtitle}</span>}
      </span>
      {children}
    </>
  );
}
