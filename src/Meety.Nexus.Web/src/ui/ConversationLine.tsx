import { Avatar, AvatarStack, ConversationItem } from '@meety-labs/ui';
import type { ChatMessage, ConversationSummary } from '../app';
import { PersonAvatar } from './PersonAvatar';
import { conversationTitle, filesText, whenText } from './texts';

/** The people of a conversation, its name, the newest message and what is unread. */
export function ConversationLine({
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
  const who = !last
    ? ''
    : last.author?.id === me
      ? 'You: '
      : kind === 'group' && last.author
        ? `${last.author.displayName}: `
        : '';
  const preview = !last
    ? 'No messages yet.'
    : last.deletedAt
      ? `${who}This message was deleted.`
      : `${who}${last.kind === 'text' ? textOf(last) : 'Not supported here.'}`;
  const [other] = others;
  const avatars =
    kind === 'direct' && other ? (
      <PersonAvatar person={other} size="compact" />
    ) : others.length > 0 ? (
      <AvatarStack more={Math.max(0, members - 1 - others.length)}>
        {others.map((person) => (
          <PersonAvatar key={person.id} person={person} size="small" shape="round" />
        ))}
      </AvatarStack>
    ) : (
      <Avatar name={title} toneKey={item.id} size="compact" />
    );
  return (
    <ConversationItem
      title={title}
      preview={preview}
      avatars={avatars}
      time={last ? whenText(last.createdAt) : undefined}
      unread={unread}
      selected={selected}
      onSelect={onSelect}
    />
  );
}

/** The text, or the files of a message without text. */
function textOf({ text, attachments = [] }: ChatMessage) {
  return text || attachments.length === 0
    ? (text ?? '')
    : filesText(attachments.map(({ name }) => name));
}
