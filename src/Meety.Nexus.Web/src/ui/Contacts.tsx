import { useEffect, useRef, type ReactNode } from 'react';
import {
  Button,
  EmptyState,
  ErrorMessage,
  Hint,
  IconButton,
  ListHeader,
  PersonList,
  PersonRow,
  SearchField,
} from '@meety-labs/ui';
import type { CallType, Contact, Person } from '../app';
import type { Recent } from './contactView';
import { Icon } from './icons';
import { PersonAvatar } from './PersonAvatar';
import { outcomeText, whenText } from './texts';
import type { SearchView } from './useContactSearch';

/** Somebody in the list. Found people may not be callable. */
export type Shown = Pick<Person, 'id' | 'displayName'> &
  Partial<Pick<Person, 'loginName' | 'picture'>> & { canCall?: boolean };

const callTypes = ['audio', 'video'] as const;
const typeName = (type: CallType) => (type === 'audio' ? 'Audio' : 'Video');
const peopleText = (count: number) => `${count} ${count === 1 ? 'person' : 'people'}`;

/** Finds people, and shows those whom the user has saved while nobody is searched. Shows only what
 * it is given; the commands come from outside. */
export function ContactList({
  contacts,
  online,
  text,
  onText,
  search,
  selected,
  onSelect,
  onCall,
  canCall,
  problem,
  newMeeting,
}: {
  contacts: readonly Contact[] | null;
  /** The IDs of people who are known to be connected. */
  online: ReadonlySet<string>;
  text: string;
  onText: (text: string) => void;
  search: SearchView;
  selected: string | null;
  onSelect: (person: Shown) => void;
  /** Called inside the click: it opens the meeting page. */
  onCall: (id: string, type: CallType) => void;
  /** New calls are possible now. */
  canCall: boolean;
  problem: string;
  /** The way to a meeting without a call, if there is one. */
  newMeeting?: ReactNode;
}) {
  const field = useRef<HTMLInputElement>(null);

  useEffect(() => {
    const jump = (event: KeyboardEvent) => {
      const input = field.current;
      // Not while the list is hidden (on phones, the details take its place).
      if (!input || (input.checkVisibility && !input.checkVisibility())) {
        return;
      }
      if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'k') {
        event.preventDefault();
        input.focus();
      }
    };
    document.addEventListener('keydown', jump);
    return () => document.removeEventListener('keydown', jump);
  }, []);

  const searching = search.status !== 'off';
  const shown: readonly Shown[] =
    search.status === 'off'
      ? (contacts ?? [])
      : search.status === 'found'
        ? search.people
        : search.status === 'searching'
          ? (search.earlier ?? [])
          : [];
  const count =
    search.status === 'searching'
      ? 'Searching…'
      : (searching || contacts) && peopleText(shown.length);
  return (
    <>
      <h2 className="title" id="people">
        Contacts
      </h2>
      {newMeeting && <div className="newmeeting">{newMeeting}</div>}
      <div className="searchbar">
        <SearchField
          ref={field}
          label="Find people"
          icon={<Icon name="search" />}
          shortcut="Ctrl K"
          placeholder="Find people…"
          value={text}
          onChange={(event) => onText(event.target.value)}
        />
      </div>
      <ListHeader count={count}>{searching ? 'Found' : 'Saved contacts'}</ListHeader>
      <ErrorMessage>{problem || (search.status === 'failed' ? search.problem : '')}</ErrorMessage>
      {search.status === 'found' && shown.length === 0 && <EmptyState>Nobody found</EmptyState>}
      {!searching && contacts?.length === 0 && (
        <EmptyState>Find people and save them with the star.</EmptyState>
      )}
      <div
        className={search.status === 'searching' ? 'earlier' : undefined}
        aria-busy={search.status === 'searching'}
      >
        <PersonList>
          {shown.map((person) => {
            const { id, displayName, loginName, canCall: callable = true } = person;
            return (
              <PersonRow
                key={id}
                title={displayName}
                subtitle={[loginName && `@${loginName}`, online.has(id) && 'Connected']
                  .filter(Boolean)
                  .join(' · ')}
                avatar={<PersonAvatar person={person} online={online.has(id)} />}
                selected={id === selected}
                onSelect={() => onSelect(person)}
                actions={
                  callable &&
                  callTypes.map((type) => (
                    <IconButton
                      key={type}
                      size="compact"
                      icon={<Icon name={type} />}
                      label={`${typeName(type)} call to ${displayName}`}
                      title={`${typeName(type)} call`}
                      disabled={!canCall}
                      onClick={() => onCall(id, type)}
                    />
                  ))
                }
              />
            );
          })}
        </PersonList>
      </div>
      <hr />
      <Hint icon={<Icon name="info" />}>Search by name or login name.</Hint>
    </>
  );
}

/** One person: saving, calling, and the last calls with them. A present call takes the place of the
 * buttons. */
export function ContactDetail({
  person,
  online,
  loginName,
  saved,
  canSave,
  onSave,
  canCall,
  onCall,
  call,
  recent,
  problem,
  onBack,
  onMessage,
  canMessage = false,
}: {
  person: Shown | null;
  /** Known to be connected. */
  online: boolean;
  loginName?: string;
  /** In the user's list; `null` while the list is not known. */
  saved: boolean | null;
  canSave: boolean;
  onSave: () => void;
  canCall: boolean;
  /** Called inside the click: it opens the meeting page. */
  onCall: (type: CallType) => void;
  /** The present call with this person, if it is shown here. */
  call: ReactNode;
  recent: Recent;
  problem: string;
  /** Back to the list, where both do not fit beside each other. */
  onBack: () => void;
  /** Opens the conversation with the person; without it there is no button. */
  onMessage?: () => void;
  canMessage?: boolean;
}) {
  if (!person) {
    return <EmptyState>Choose a person to call.</EmptyState>;
  }
  const { displayName, canCall: callable = true } = person;
  return (
    <div className="detail">
      <div className="header">
        <span className="back">
          <IconButton label="Back to contacts" icon={<Icon name="back" />} onClick={onBack} />
        </span>
        <span className="eyebrow">Contact details</span>
        <IconButton
          label={`${displayName} in my list`}
          title={saved ? 'Saved' : 'Save'}
          tone="favourite"
          aria-pressed={!!saved}
          disabled={!canSave}
          icon={<Icon name="star" />}
          onClick={onSave}
        />
      </div>
      <div className="hero">
        <PersonAvatar person={person} online={online} size="large" />
        {/* With a call, the call names the person. */}
        {!call && <h2>{displayName}</h2>}
        {!call && loginName && <p>@{loginName}</p>}
        {!call && online && <p className="online">Connected</p>}
      </div>
      <ErrorMessage>{problem}</ErrorMessage>
      {call ??
        (callable && (
          <>
            <div className="actions">
              {callTypes.map((type) => (
                <Button
                  key={type}
                  grow
                  variant={type === 'video' ? 'primary' : 'secondary'}
                  icon={<Icon name={type} />}
                  disabled={!canCall}
                  onClick={() => onCall(type)}
                >
                  {`${typeName(type)} call`}
                </Button>
              ))}
            </div>
            <Hint icon={<Icon name="external" />}>The meeting opens in its own tab.</Hint>
          </>
        ))}
      {onMessage && (
        <div className="actions">
          <Button grow icon={<Icon name="messages" />} disabled={!canMessage} onClick={onMessage}>
            Message
          </Button>
        </div>
      )}
      <div className="activity">
        <h3>{recent.missedOnly ? 'Recent missed calls' : 'Recent calls'}</h3>
        {!recent.loading && recent.calls.length === 0 && (
          <p className="small">{recent.partial ? 'None recently' : 'No calls yet'}</p>
        )}
        <ul>
          {recent.calls.map((past) => (
            <li key={past.id} className="entry">
              <span className={past.missed ? 'eventicon missed' : 'eventicon'}>
                <Icon
                  name={past.missed ? 'missed' : past.role === 'caller' ? 'outgoing' : 'incoming'}
                />
              </span>
              <span className="grow">
                <span className="name">{outcomeText(past)}</span>
                <span className="meta">{typeName(past.type)}</span>
              </span>
              <time className="time" dateTime={past.startedAt}>
                {whenText(past.startedAt)}
              </time>
            </li>
          ))}
        </ul>
      </div>
    </div>
  );
}
