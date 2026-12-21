import { useEffect, useRef, useState, type FormEvent, type KeyboardEvent } from 'react';
import { Button, EmptyState, ErrorMessage, IconButton, InlineConfirm } from '@meety-labs/ui';
import type { ChatMessage, ChatState } from '../app';
import { Icon } from './icons';
import { conversationTitle, refusalText, whenText } from './texts';
import { useAction } from './useAction';

/** As the server allows. */
export const longestMessage = 4000;

/**
 * One conversation: its messages, and what the user writes. It shows only what it is given, so a
 * page of its own can show it as well, beside a meeting.
 */
export function ConversationView({
  chat,
  me,
  connected,
  onBack,
  onMembers,
  onOlder,
  onSend,
  onResend,
  onDiscard,
  onEdit,
  onDelete,
}: {
  chat: ChatState;
  /** The ID of the own user. */
  me: string;
  connected: boolean;
  /** Back to the list, where both do not fit beside each other. */
  onBack?: () => void;
  /** Opens the members; only for groups. */
  onMembers?: () => void;
  onOlder: () => Promise<void>;
  onSend: (text: string) => void;
  onResend: (requestId: string) => void;
  onDiscard: (requestId: string) => void;
  onEdit: (messageId: string, text: string) => Promise<void>;
  onDelete: (messageId: string) => Promise<void>;
}) {
  const { details, messages, outbox, loaded, gone, older } = chat;
  const others = details?.members.filter(({ user }) => user.id !== me).map(({ user }) => user);
  const title = details
    ? conversationTitle(details.name ?? null, others ?? [], details.members.length)
    : '';
  const [open, setOpen] = useState<{ id: string; mode: 'edit' | 'delete' } | null>(null);
  const loading = useAction();
  const changing = useAction();
  const log = useRef<HTMLDivElement>(null);
  const last = messages.at(-1)?.id;

  // The newest message is in sight when it comes, also an own one on its way.
  useEffect(() => {
    const element = log.current;
    if (element) {
      element.scrollTop = element.scrollHeight;
    }
  }, [last, outbox.length]);

  return (
    <section className="chat" aria-label={title || 'Conversation'}>
      <div className="header">
        {onBack && (
          <span className="back">
            <IconButton
              label="Back to conversations"
              icon={<Icon name="back" />}
              onClick={onBack}
            />
          </span>
        )}
        <h2 className="chattitle">{title}</h2>
        {onMembers && details?.kind === 'group' && (
          <Button onClick={onMembers}>{`Members (${details.members.length})`}</Button>
        )}
      </div>
      {!loaded && <EmptyState>Loading…</EmptyState>}
      {gone && <EmptyState>You are not in this conversation.</EmptyState>}
      {loaded && !gone && (
        <>
          <div className="messages" ref={log}>
            {older && (
              <Button disabled={loading.busy} onClick={() => void loading.run(onOlder)}>
                Show older
              </Button>
            )}
            <ErrorMessage>{loading.problem}</ErrorMessage>
            {messages.length === 0 && outbox.length === 0 && (
              <p className="small">No messages yet.</p>
            )}
            <ol aria-label="Messages">
              {messages.map((message) => (
                <MessageRow
                  key={message.id}
                  message={message}
                  own={message.author?.id === me}
                  open={open?.id === message.id ? open.mode : null}
                  onOpen={(mode) => setOpen(mode ? { id: message.id, mode } : null)}
                  canChange={connected && !changing.busy}
                  onEdit={(text) =>
                    void changing.run(async () => {
                      await onEdit(message.id, text);
                      setOpen(null);
                    })
                  }
                  onDelete={() =>
                    void changing.run(async () => {
                      await onDelete(message.id);
                      setOpen(null);
                    })
                  }
                  problem={open?.id === message.id ? changing.problem : ''}
                />
              ))}
              {outbox.map(({ requestId, text, refused }) => (
                <li key={requestId} className="message own pending">
                  <p className="text">{text}</p>
                  {refused === null ? (
                    <span className="meta">Sending…</span>
                  ) : (
                    <>
                      <ErrorMessage>{`Not sent. ${refusalText(refused)}`}</ErrorMessage>
                      <span className="actions start">
                        <Button onClick={() => onResend(requestId)}>Send again</Button>
                        <Button onClick={() => onDiscard(requestId)}>Discard</Button>
                      </span>
                    </>
                  )}
                </li>
              ))}
            </ol>
          </div>
          <Composer onSend={onSend} />
        </>
      )}
    </section>
  );
}

function MessageRow({
  message,
  own,
  open,
  onOpen,
  canChange,
  onEdit,
  onDelete,
  problem,
}: {
  message: ChatMessage;
  own: boolean;
  open: 'edit' | 'delete' | null;
  onOpen: (mode: 'edit' | 'delete' | null) => void;
  canChange: boolean;
  onEdit: (text: string) => void;
  onDelete: () => void;
  problem: string;
}) {
  const { author, kind, text, createdAt, editedAt, deletedAt } = message;
  const deleted = deletedAt !== null && deletedAt !== undefined;
  const known = kind === 'text';
  const [draft, setDraft] = useState(text ?? '');
  const changeable = own && known && !deleted;
  return (
    <li className={own ? 'message own' : 'message'}>
      <span className="meta">
        <span className="name">{own ? 'You' : (author?.displayName ?? 'Former user')}</span>{' '}
        <time dateTime={createdAt}>{whenText(createdAt)}</time>
        {editedAt && !deleted && ' · edited'}
      </span>
      {open === 'edit' ? (
        <form
          className="edit"
          onSubmit={(event) => {
            event.preventDefault();
            if (draft.trim()) onEdit(draft);
          }}
        >
          <textarea
            aria-label="Message"
            value={draft}
            maxLength={longestMessage}
            onChange={(event) => setDraft(event.target.value)}
          />
          <span className="actions start">
            <Button type="submit" variant="primary" disabled={!canChange || !draft.trim()}>
              Save
            </Button>
            <Button onClick={() => onOpen(null)}>Cancel</Button>
          </span>
        </form>
      ) : (
        <p className={deleted || !known ? 'text gone' : 'text'}>
          {deleted ? 'Deleted' : known ? text : 'Not supported here.'}
        </p>
      )}
      {changeable && open === null && (
        <span className="change">
          <Button
            onClick={() => {
              setDraft(text ?? '');
              onOpen('edit');
            }}
          >
            Edit
          </Button>
          <Button hidden={open === 'delete'} onClick={() => onOpen('delete')}>
            Delete
          </Button>
        </span>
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
          Delete for everybody?
        </InlineConfirm>
      )}
      <ErrorMessage>{problem}</ErrorMessage>
    </li>
  );
}

/** Enter sends; Shift+Enter starts a new line. Messages wait for the connection. */
function Composer({ onSend }: { onSend: (text: string) => void }) {
  const [text, setText] = useState('');
  const send = (event?: FormEvent) => {
    event?.preventDefault();
    if (text.trim()) {
      onSend(text);
      setText('');
    }
  };
  const onKey = (event: KeyboardEvent<HTMLTextAreaElement>) => {
    if (event.key === 'Enter' && !event.shiftKey && !event.nativeEvent.isComposing) {
      send(event);
    }
  };
  return (
    <form className="composer" onSubmit={send}>
      <textarea
        aria-label="New message"
        placeholder="Message"
        rows={2}
        value={text}
        maxLength={longestMessage}
        onChange={(event) => setText(event.target.value)}
        onKeyDown={onKey}
      />
      <Button type="submit" variant="primary" disabled={!text.trim()}>
        Send
      </Button>
    </form>
  );
}
