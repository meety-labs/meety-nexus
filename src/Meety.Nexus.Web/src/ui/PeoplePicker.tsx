import { useState } from 'react';
import {
  EmptyState,
  ErrorMessage,
  IconButton,
  PersonList,
  PersonRow,
  SearchField,
  Tag,
} from '@meety-labs/ui';
import type { Client, Contact, Person } from '../app';
import { Icon } from './icons';
import { PersonAvatar } from './PersonAvatar';
import { useContactSearch } from './useContactSearch';

/** Saved contacts, or people found by name. */
export function PeoplePicker({
  client,
  contacts,
  chosen,
  onChoose,
  onDrop,
  label = 'Add people',
}: {
  client: Client;
  contacts: readonly Contact[] | null;
  /** Already chosen: they are not offered again. */
  chosen: readonly Pick<Person, 'id' | 'displayName' | 'picture'>[];
  onChoose: (person: Person) => void;
  /** Without it the chosen ones are not shown. */
  onDrop?: (id: string) => void;
  label?: string;
}) {
  const [text, setText] = useState('');
  const search = useContactSearch(text, client.search);
  const taken = new Set(chosen.map(({ id }) => id));
  const offered: readonly Person[] =
    search.status === 'found'
      ? search.people
      : search.status === 'searching'
        ? (search.earlier ?? [])
        : (contacts ?? []);
  const free = offered.filter(({ id }) => !taken.has(id));
  return (
    <div className="picker">
      {onDrop && chosen.length > 0 && (
        <ul className="chosen" aria-label="Chosen">
          {chosen.map((person) => (
            <li key={person.id}>
              <Tag>{person.displayName}</Tag>
              <IconButton
                label={`Remove ${person.displayName}`}
                icon={<Icon name="close" />}
                onClick={() => onDrop(person.id)}
              />
            </li>
          ))}
        </ul>
      )}
      <SearchField
        label={label}
        icon={<Icon name="search" />}
        placeholder="Find people…"
        value={text}
        onChange={(event) => setText(event.target.value)}
      />
      <ErrorMessage>{search.status === 'failed' ? search.problem : ''}</ErrorMessage>
      {search.status === 'found' && free.length === 0 && <EmptyState>Nobody found</EmptyState>}
      {free.length > 0 && (
        <PersonList label={search.status === 'off' ? 'Saved contacts' : 'Found'}>
          {free.slice(0, 20).map((person) => (
            <PersonRow
              key={person.id}
              title={person.displayName}
              subtitle={`@${person.loginName}`}
              avatar={<PersonAvatar person={person} size="compact" />}
              selectLabel={`Add ${person.displayName}`}
              onSelect={() => {
                onChoose(person);
                setText('');
              }}
            />
          ))}
        </PersonList>
      )}
    </div>
  );
}
