import { useState } from 'react';
import { Button, ErrorMessage, IconButton, Switch, TextField } from '@meety-labs/ui';
import type { Client, Contact, Person } from '../app';
import { Icon } from './icons';
import { PeoplePicker } from './PeoplePicker';
import { useAction } from './useAction';

/** The longest name of a group, as the server allows it. */
export const groupNameLength = 64;

/** One person: a conversation of two. More people, or a name: a group. */
export function NewConversation({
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
        maxLength={groupNameLength}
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
