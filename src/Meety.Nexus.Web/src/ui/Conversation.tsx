import { useState, type ReactNode } from 'react';
import {
  Button,
  ChatPane,
  Composer,
  DayDivider,
  EmptyState,
  ErrorMessage,
  IconButton,
  MessageRow,
  TypingIndicator,
} from '@meety-labs/ui';
import { EditConflict, type TimelineState } from '../app';
import { Icon } from './icons';
import { DraftFileList, MessageFiles, type FileUrl } from './MessageFiles';
import { dayText, refusalText, repliesText, sameDay, typingText } from './texts';
import { longestMessage, TimelineMessage, type MessageMode } from './TimelineMessage';
import { useAction } from './useAction';

/** Messages of one author within this time are shown as one block. */
const together = 5 * 60_000;

/** What a timeline view needs to change messages; the same for a conversation and a thread. */
export interface TimelineActions {
  onOlder: () => Promise<void>;
  onSend: (text: string) => void;
  onResend: (requestId: string) => void;
  onDiscard: (requestId: string) => void;
  onTyped: () => void;
  /** With the IDs of the files the message keeps; new files of the edit join them. `revision`: the content revision
   * that the edit began from. Resolves with whether it was saved: not while new files upload or were refused. */
  onEdit: (
    messageId: string,
    revision: number,
    text: string,
    keep: readonly string[],
  ) => Promise<boolean>;
  /** Missing where the server takes no files. */
  onAttachToEdit?: ((files: File[]) => void) | undefined;
  onDetachFromEdit: (key: string) => void;
  /** Tries refused files again: of the edit with `inEdit`, else of the draft. */
  onRetryFiles: (inEdit: boolean) => void;
  /** Leaves the refused files out, so that the others can go. */
  onLeaveOutFiles: (inEdit: boolean) => void;
  /** The edit is left: its new files go. */
  onEndEdit: () => void;
  onDelete: (messageId: string) => Promise<void>;
  onReact: (messageId: string, emoji: string, on: boolean) => Promise<void>;
  /** Where the files of the conversation are. */
  fileUrl: FileUrl;
  /** Missing where the server takes no files. */
  onAttach?: ((files: File[]) => void) | undefined;
  onDetach: (key: string) => void;
}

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
  closed,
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
  /** Why nothing can be written here; then there is no composer. */
  closed?: string | undefined;
  actions: TimelineActions;
}) {
  const { messages, outbox, loaded, gone, older, typing, files, editFiles } = timeline;
  /** `revision`: of an edit, the content revision it began from; it stays while other devices change the message, so
   * saving cannot overwrite what this person has not seen. After a conflict it is the one shown with it. */
  const [open, setOpenState] = useState<{
    id: string;
    mode: MessageMode;
    revision?: number;
  } | null>(null);
  const setOpen = (next: { id: string; mode: MessageMode; revision?: number } | null) => {
    if (open?.mode === 'edit' && (next?.mode !== 'edit' || next.id !== open.id))
      actions.onEndEdit();
    setOpenState(next);
  };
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
      <TimelineMessage
        key={message.id}
        message={message}
        fileUrl={actions.fileUrl}
        me={me}
        continued={continued}
        open={open?.id === message.id ? open.mode : null}
        onOpen={(mode) =>
          setOpen(
            mode === 'edit'
              ? { id: message.id, mode, revision: message.contentRevision }
              : mode
                ? { id: message.id, mode }
                : null,
          )
        }
        canChange={connected && !changing.busy}
        editFiles={
          actions.onAttachToEdit && {
            added: editFiles,
            onAttach: actions.onAttachToEdit,
            onDetach: actions.onDetachFromEdit,
            onRetry: () => actions.onRetryFiles(true),
            onLeaveOut: () => actions.onLeaveOutFiles(true),
          }
        }
        onEdit={(text, keep) =>
          void changing.run(async () => {
            const began = open?.id === message.id ? open.revision : undefined;
            try {
              if (await actions.onEdit(message.id, began ?? message.contentRevision, text, keep)) {
                setOpen(null); // Saved; otherwise the edit stays open with its draft and files.
              }
            } catch (error) {
              if (error instanceof EditConflict) {
                // The message as it is now is shown: saving again replaces that one, knowingly.
                setOpenState({
                  id: message.id,
                  mode: 'edit',
                  revision: error.current.contentRevision,
                });
              }
              throw error;
            }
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
      // The count of the server: older replies may not be loaded. Sent ones count before it knows them.
      const count = Math.max(message.replies, messages.length - 1) + outbox.length;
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
        !gone &&
        (closed ? (
          <p className="composerclosed" role="status">
            {closed}
          </p>
        ) : (
          <>
            <Composer
              label={thread ? 'Reply' : 'New message'}
              placeholder={placeholder}
              maxLength={longestMessage}
              onSend={actions.onSend}
              onTyping={actions.onTyped}
              {...(actions.onAttach ? { onAttach: actions.onAttach } : {})}
              files={
                <DraftFileList
                  files={files}
                  onRemove={actions.onDetach}
                  onRetry={() => actions.onRetryFiles(false)}
                  onLeaveOut={() => actions.onLeaveOutFiles(false)}
                />
              }
              attached={files.some((file) => file.uploaded !== null)}
              // Refused files wait to be tried again or left out: never sent without them unasked.
              waiting={files.some((file) => file.uploaded === null)}
            />
            <TypingIndicator>{typingText(typingNames)}</TypingIndicator>
          </>
        ))
      }
    >
      {!loaded && <EmptyState>Loading…</EmptyState>}
      {gone && (
        <EmptyState>{thread ? 'This message is gone.' : 'This conversation is gone.'}</EmptyState>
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
          {outbox.map(({ requestId, text, attachments, refused }) => (
            <MessageRow
              key={requestId}
              author="You"
              time={refused === null ? 'Sending…' : 'Not sent'}
              dateTime=""
              pending
              footer={
                <>
                  <MessageFiles files={attachments} url={actions.fileUrl} />
                  {refused !== null && (
                    <>
                      <ErrorMessage>{`Not sent. ${refusalText(refused)}`}</ErrorMessage>
                      <span className="actions start">
                        <Button onClick={() => actions.onResend(requestId)}>Send again</Button>
                        <Button onClick={() => actions.onDiscard(requestId)}>Discard</Button>
                      </span>
                    </>
                  )}
                </>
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
