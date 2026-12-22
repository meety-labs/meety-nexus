import { IconButton, PersonList, PersonRow } from '@meety-labs/ui';
import type { Client, ConversationDetails } from '../app';
import { ConversationActions } from './ConversationActions';
import { Icon } from './icons';
import { PersonAvatar } from './PersonAvatar';
import { chatTitle } from './texts';

/** A direct conversation: the other person, and clearing or deleting it. */
export function DirectDetails({
  client,
  id,
  details,
  me,
  connected,
  onBack,
  onGone,
}: {
  client: Client;
  id: string;
  details: ConversationDetails;
  me: string;
  connected: boolean;
  onBack: () => void;
  /** After deleting. */
  onGone: () => void;
}) {
  const others = details.members.filter(({ user }) => user.id !== me);
  return (
    <div className="members-page">
      <div className="header">
        <IconButton label="Back to the conversation" icon={<Icon name="back" />} onClick={onBack} />
        <h2 className="chattitle">{chatTitle(details, me)}</h2>
      </div>
      <PersonList label="With">
        {others.map(({ user }) => (
          <PersonRow
            key={user.id}
            title={user.displayName}
            subtitle={user.loginName}
            avatar={<PersonAvatar person={user} size="compact" />}
          />
        ))}
      </PersonList>
      <ConversationActions
        client={client}
        id={id}
        details={details}
        me={me}
        connected={connected}
        onGone={onGone}
      />
    </div>
  );
}
