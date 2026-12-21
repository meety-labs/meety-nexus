import { useEffect, useState, type ReactNode } from 'react';
import { SplitView } from '@meety-labs/ui';
import type { CallType, Client, Contact, HistoryState } from '../app';
import { ContactDetail, ContactList, type Shown } from './Contacts';
import { recentWith } from './contactView';
import { useAction } from './useAction';
import { useContactSearch } from './useContactSearch';

/**
 * The contacts page: holds what the page needs from the client and gives the views only data and
 * callbacks. One call can be placed at a time, from the list or from the details; its problem is
 * shown where it was placed.
 */
export function ContactsPage({
  client,
  contacts,
  online,
  newMeeting,
  history,
  connected,
  free,
  person,
  showDetail,
  onSelect,
  onBack,
  call,
  notices,
  onMessage,
}: {
  client: Client;
  contacts: readonly Contact[] | null;
  online: ReadonlySet<string>;
  newMeeting: ReactNode;
  history: HistoryState;
  connected: boolean;
  /** New calls are possible. */
  free: boolean;
  /** The person in the details. */
  person: Shown | null;
  showDetail: boolean;
  onSelect: (person: Shown) => void;
  onBack: () => void;
  /** The present call with the person in the details, if it is shown there. */
  call: ReactNode;
  notices: ReactNode;
  /** Opens the conversation with a person; only where the server offers messages. */
  onMessage?: (personId: string) => Promise<void>;
}) {
  useEffect(() => client.watchContacts(), [client]);
  useEffect(() => client.watchOnline(), [client]);
  const [text, setText] = useState('');
  const search = useContactSearch(text, client.search);
  const calling = useAction();
  const [callFrom, setCallFrom] = useState<{ from: 'list' | 'detail'; id: string } | null>(null);
  const saving = useAction();
  const messaging = useAction();
  const [savingFor, setSavingFor] = useState<string | null>(null);

  const place = (id: string, type: CallType, from: 'list' | 'detail') => {
    setCallFrom({ from, id });
    void calling.run(() => client.call(id, type));
  };
  const canCall = free && !calling.busy;

  const saved = person && contacts ? contacts.some((contact) => contact.id === person.id) : null;
  // The directory is newer than what was chosen, and a call names less.
  const contact = contacts?.find(({ id }) => id === person?.id);
  const loginName = contact?.loginName ?? person?.loginName;
  const toggleSaved = () => {
    if (!person) {
      return;
    }
    const { id } = person;
    setSavingFor(id);
    void saving.run(() => (saved ? client.removeContact(id) : client.addContact(id)));
  };

  return (
    <SplitView
      top={notices}
      showDetail={showDetail}
      listLabelledBy="people"
      list={
        <ContactList
          contacts={contacts}
          online={online}
          newMeeting={newMeeting}
          text={text}
          onText={setText}
          search={search}
          selected={person?.id ?? null}
          onSelect={onSelect}
          onCall={(id, type) => place(id, type, 'list')}
          canCall={canCall}
          problem={callFrom?.from === 'list' ? calling.problem : ''}
        />
      }
      detailLabel="Contact details"
      detail={
        <ContactDetail
          person={person && { ...person, picture: (contact ?? person).picture }}
          online={!!person && online.has(person.id)}
          loginName={loginName}
          saved={saved}
          canSave={connected && saved !== null && !saving.busy}
          onSave={toggleSaved}
          canCall={canCall}
          onCall={(type) => person && place(person.id, type, 'detail')}
          call={call}
          recent={person ? recentWith(history, person.id) : recentWith(history, '')}
          problem={
            (callFrom?.from === 'detail' && callFrom.id === person?.id ? calling.problem : '') ||
            (savingFor === person?.id ? saving.problem : '') ||
            messaging.problem
          }
          onBack={onBack}
          onMessage={
            onMessage && person && person.canCall !== false
              ? () => void messaging.run(() => onMessage(person.id))
              : undefined
          }
          canMessage={connected && !messaging.busy}
        />
      }
    />
  );
}
