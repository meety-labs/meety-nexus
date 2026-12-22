import { useState } from 'react';
import {
  Button,
  ErrorMessage,
  IconButton,
  InlineConfirm,
  ListHeader,
  PersonList,
  PersonRow,
  Switch,
  Tag,
  TextField,
} from '@meety-labs/ui';
import type { ChatState, Client, Contact, ConversationDetails } from '../app';
import { Icon } from './icons';
import { groupNameLength } from './NewConversation';
import { PeoplePicker } from './PeoplePicker';
import { PersonAvatar } from './PersonAvatar';
import { chatTitle } from './texts';
import { useAction } from './useAction';

/** Everybody sees the members; owners change them. */
export function GroupMembers({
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
  const [leaving, setLeaving] = useState(false);
  const action = useAction();
  const canChange = connected && !action.busy;
  const title = chatTitle(details, me);

  return (
    <div className="members-page">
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
            maxLength={groupNameLength}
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
        <Button variant="danger" hidden={leaving} onClick={() => setLeaving(true)}>
          Leave
        </Button>
      </div>
      {leaving && (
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
          onCancel={() => setLeaving(false)}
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
