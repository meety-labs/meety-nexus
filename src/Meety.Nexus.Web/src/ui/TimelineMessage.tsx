import { useState } from 'react';
import {
  AddReactionIcon,
  Button,
  EmojiPicker,
  ErrorMessage,
  InlineConfirm,
  MessageAction,
  MessageRow,
  ReactionBar,
  ThreadSummary,
} from '@meety-labs/ui';
import type { ChatMessage } from '../app';
import { Icon } from './icons';
import { LinkedText } from './LinkedText';
import { MessageFiles, type FileUrl } from './MessageFiles';
import { PersonAvatar } from './PersonAvatar';
import { clockText, reactionText, repliesText, whenText } from './texts';

/** As the server allows. */
export const longestMessage = 4000;

/** What is open on a message: its edit form, the question before deleting, or the emoji picker. */
export type MessageMode = 'edit' | 'delete' | 'react';

/** One message with its buttons, reactions, thread and the forms to change it. */
export function TimelineMessage({
  message,
  fileUrl,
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
  fileUrl: FileUrl;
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
  const files = message.attachments ?? [];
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
          {known && !deleted && <MessageFiles files={files} url={fileUrl} />}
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
            text ? (
              <LinkedText text={text} />
            ) : null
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
        dir="auto"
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
