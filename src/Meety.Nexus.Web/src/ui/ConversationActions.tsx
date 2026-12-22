import { useState } from 'react';
import { Button, ErrorMessage, InlineConfirm } from '@meety-labs/ui';
import type { Client, ConversationDetails } from '../app';
import { useAction } from './useAction';

type Asking = 'leave' | 'clear' | 'delete';

/**
 * Leaving a group, clearing the history for the own user, and deleting the conversation for
 * everybody: owners of a group, either member of a direct conversation. Each asks first.
 */
export function ConversationActions({
  client,
  id,
  details,
  me,
  connected,
  onGone,
}: {
  client: Client;
  id: string;
  details: ConversationDetails;
  me: string;
  connected: boolean;
  /** After leaving or deleting: the conversation is not there any more for the user. */
  onGone: () => void;
}) {
  const [asking, setAsking] = useState<Asking | null>(null);
  const action = useAction();
  const group = details.kind === 'group';
  const owner = details.role === 'owner';
  const owners = details.members.filter(({ role }) => role === 'owner').length;
  const alone = details.members.length === 1;

  const run = (work: () => Promise<void>, gone: boolean) =>
    void action.run(async () => {
      await work();
      setAsking(null);
      if (gone) onGone();
    });

  const questions: Record<Asking, { label: string; text: string; confirm: () => void }> = {
    leave: {
      label: 'Leave',
      text: alone
        ? 'The conversation is deleted with you.'
        : owner && owners === 1
          ? 'Another member becomes owner.'
          : 'You no longer see the messages.',
      confirm: () => run(() => client.removeMember(id, me), true),
    },
    clear: {
      label: 'Clear history',
      text: 'The messages disappear for you, not for the others.',
      confirm: () => run(client.clearConversation, false),
    },
    delete: {
      label: 'Delete',
      text: group
        ? 'The conversation and its messages are deleted for all members.'
        : 'The conversation and its messages are deleted for both of you.',
      confirm: () => run(() => client.deleteConversation(id), true),
    },
  };
  const choices: Asking[] = [
    ...(group ? (['leave'] as const) : []),
    'clear',
    ...(!group || owner ? (['delete'] as const) : []),
  ];
  const question = asking ? questions[asking] : null;

  return (
    <>
      <div className="actions start">
        {choices.map((choice) => (
          <Button
            key={choice}
            variant={choice === 'clear' ? 'secondary' : 'danger'}
            hidden={!!question}
            onClick={() => setAsking(choice)}
          >
            {choice === 'delete' ? 'Delete conversation' : questions[choice].label}
          </Button>
        ))}
      </div>
      {asking && question && (
        <InlineConfirm
          label={question.label}
          confirmLabel={question.label}
          tone={asking === 'clear' ? 'default' : 'danger'}
          confirmDisabled={!connected || action.busy}
          onConfirm={question.confirm}
          onCancel={() => setAsking(null)}
        >
          {question.text}
        </InlineConfirm>
      )}
      <ErrorMessage>{action.problem}</ErrorMessage>
    </>
  );
}
