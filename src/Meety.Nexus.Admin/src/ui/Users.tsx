import { useCallback, useState } from 'react';
import type { InstallationDefaultsInfo, Session, UserInfo } from '../api';
import { useAction, useLoaded } from './hooks';
import { Field, PageTitle, ProblemLine } from './parts';

export function Users({ session }: { session: Session }) {
  const [text, setText] = useState('');
  const [search, setSearch] = useState('');
  const load = useCallback(
    (signal: AbortSignal) => session.requests.users(search, undefined, signal),
    [session, search],
  );
  const { value, problem } = useLoaded(session, load);
  return (
    <main>
      <PageTitle>Users</PageTitle>
      <form
        className="line"
        role="search"
        onSubmit={(event) => {
          event.preventDefault();
          setSearch(text.trim());
        }}
      >
        <Field
          label="Part of a name"
          type="search"
          value={text}
          onChange={(event) => setText(event.target.value)}
          maxLength={64}
        />
        <button>Search</button>
      </form>
      <ProblemLine text={problem} />
      {value ? (
        <List key={search} session={session} search={search} first={value} />
      ) : (
        !problem && <p>Loading…</p>
      )}
      <NewUser session={session} />
      <Defaults session={session} />
    </main>
  );
}

function List({
  session,
  search,
  first,
}: {
  session: Session;
  search: string;
  first: { users: UserInfo[]; more: boolean };
}) {
  const [older, setOlder] = useState<{ users: UserInfo[]; more: boolean }>();
  const { busy, problem, run } = useAction(session);
  const users = [...first.users, ...(older?.users ?? [])];
  const last = users.at(-1);
  if (!last) {
    return <p>No users found.</p>;
  }
  return (
    <section className="card">
      <table>
        <thead>
          <tr>
            <th>Login name</th>
            <th>Display name</th>
            <th>Devices</th>
            <th>State</th>
          </tr>
        </thead>
        <tbody>
          {users.map((user) => (
            <tr key={user.id}>
              <td>
                <a href={`#/users/${user.id}`}>{user.loginName}</a>
              </td>
              <td>{user.displayName}</td>
              <td>
                {user.devices}
                {user.connected > 0 && ` (${user.connected} connected)`}
              </td>
              <td>{user.disabled ? 'Disabled' : user.codeExpiresAt ? 'Has an unused code' : ''}</td>
            </tr>
          ))}
        </tbody>
      </table>
      <ProblemLine text={problem} />
      {(older ?? first).more && (
        <button
          disabled={busy}
          onClick={() =>
            void run(async () => {
              const next = await session.requests.users(search, last.loginName);
              setOlder({ users: [...(older?.users ?? []), ...next.users], more: next.more });
            })
          }
        >
          More
        </button>
      )}
    </section>
  );
}

function NewUser({ session }: { session: Session }) {
  const [login, setLogin] = useState('');
  const [name, setName] = useState('');
  const [email, setEmail] = useState('');
  const { busy, problem, run } = useAction(session);
  return (
    <form
      className="card"
      aria-labelledby="new-user"
      onSubmit={(event) => {
        event.preventDefault();
        void run(async () => {
          const user = await session.requests.createUser(login, name, email);
          location.hash = `#/users/${user.id}`;
        });
      }}
    >
      <h2 id="new-user">New user</h2>
      <div className="line">
        <Field
          label="Login name"
          value={login}
          onChange={(event) => setLogin(event.target.value)}
          autoCapitalize="none"
          autoComplete="off"
          maxLength={64}
          required
        />
        <Field
          label="Display name"
          placeholder={login}
          value={name}
          onChange={(event) => setName(event.target.value)}
          autoComplete="off"
          maxLength={64}
        />
        <Field
          label="E-mail (optional)"
          type="email"
          value={email}
          onChange={(event) => setEmail(event.target.value)}
          autoComplete="off"
        />
        <button className="main" disabled={busy}>
          Create
        </button>
      </div>
      <ProblemLine text={problem} />
    </form>
  );
}

function Defaults({ session }: { session: Session }) {
  const load = useCallback((signal: AbortSignal) => session.requests.settings(signal), [session]);
  const { value, problem: loadProblem } = useLoaded(session, load);
  const [changed, setChanged] = useState<InstallationDefaultsInfo>();
  const { busy, problem, run } = useAction(session);
  const shown = changed ?? value;
  return (
    <section className="card" aria-labelledby="defaults">
      <h2 id="defaults">New users</h2>
      {shown && (
        <label className="check">
          <input
            type="checkbox"
            checked={shown.newUsersRemovePhotoLocation}
            disabled={busy}
            onChange={(event) => {
              const wanted = { newUsersRemovePhotoLocation: event.target.checked };
              void run(async () => setChanged(await session.requests.changeSettings(wanted)));
            }}
          />
          Remove location from photos
        </label>
      )}
      <p className="hint">Users can change it in their settings.</p>
      <ProblemLine text={problem ?? loadProblem} />
    </section>
  );
}
