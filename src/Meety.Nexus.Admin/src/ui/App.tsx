import { useEffect, useRef, useState, useSyncExternalStore } from 'react';
import type { Session } from '../api';
import { Account } from './Account';
import { Audit } from './Audit';
import { useAction, useRoute } from './hooks';
import { Overview } from './Overview';
import { Invitations } from './Invitations';
import { Field, ProblemLine } from './parts';
import { Files } from './Files';
import { Recovery } from './Recovery';
import { User } from './User';
import { Users } from './Users';

const pages = [
  ['', 'Overview'],
  ['users', 'Users'],
  ['invitations', 'Invitations'],
  ['files', 'Files'],
  ['audit', 'Audit records'],
  ['recovery', 'Recovery'],
  ['account', 'My account'],
] as const;

export function App({ session, setupCode }: { session: Session; setupCode: string | null }) {
  const state = useSyncExternalStore(session.subscribe, () => session.state);
  const [code, setCode] = useState(setupCode);

  useEffect(() => {
    const stop = new AbortController();
    void session.start(stop.signal);
    return () => stop.abort();
  }, [session]);

  if (code !== null) {
    return <SetUp session={session} code={code} done={() => setCode(null)} />;
  }
  if (state.phase === 'starting') {
    return (
      <main className="narrow">{state.away ? <Away what={state.away} /> : <p>Loading…</p>}</main>
    );
  }
  if (state.phase === 'signedOut') {
    return <SignIn session={session} ended={state.ended} />;
  }
  return (
    <>
      <Frame session={session} name={state.name} />
      {(state.away || state.endsSoon) && (
        <div className="notice" role="status">
          {state.away ? (
            <Away what={state.away} />
          ) : (
            <p>You will be signed out soon. Click or type to stay.</p>
          )}
        </div>
      )}
      <Page session={session} />
      {state.passwordWanted && <PasswordAgain session={session} />}
    </>
  );
}

const Away = ({ what }: { what: 'nexus' | 'database' }) => (
  <p>
    {what === 'database' ? 'Nexus cannot use its database.' : 'Nexus does not answer.'} Trying
    again…
  </p>
);

const Brand = () => (
  <span className="brand">
    <picture>
      <source srcSet="/branding/nexus-logo-dark.svg" media="(prefers-color-scheme: dark)" />
      <img
        className="logo"
        src="/branding/nexus-logo-light.svg"
        alt="Nexus"
        width="425"
        height="145"
      />
    </picture>{' '}
    Admin
  </span>
);

function Frame({ session, name }: { session: Session; name: string }) {
  const { parts } = useRoute();
  const { busy, problem, run } = useAction(session);
  return (
    <header>
      <Brand />
      <nav aria-label="Pages">
        {pages.map(([path, title]) => (
          <a
            key={path}
            href={`#/${path}`}
            aria-current={(parts[0] ?? '') === path ? 'page' : undefined}
          >
            {title}
          </a>
        ))}
      </nav>
      <span>{name}</span>
      <button disabled={busy} onClick={() => void run(() => session.signOut())}>
        Sign out
      </button>
      <ProblemLine text={problem} />
    </header>
  );
}

function Page({ session }: { session: Session }) {
  const { parts, query } = useRoute();
  const [page = '', id] = parts;
  switch (page) {
    case 'users':
      return id ? <User key={id} session={session} id={id} /> : <Users session={session} />;
    case 'invitations':
      return <Invitations session={session} />;
    case 'files':
      return <Files session={session} />;
    case 'audit':
      return <Audit key={query.get('user')} session={session} user={query.get('user')} />;
    case 'recovery':
      return <Recovery session={session} />;
    case 'account':
      return <Account session={session} />;
    default:
      return <Overview session={session} />;
  }
}

function SignIn({ session, ended }: { session: Session; ended: boolean }) {
  const [name, setName] = useState('');
  const [password, setPassword] = useState('');
  const { busy, problem, run } = useAction(session);
  return (
    <main className="narrow">
      <form
        className="card"
        onSubmit={(event) => {
          event.preventDefault();
          void run(() => session.signIn(name, password));
        }}
      >
        <h1>
          <Brand />
        </h1>
        {ended && <p role="status">Your session has ended.</p>}
        <Field
          label="Name"
          value={name}
          onChange={(event) => setName(event.target.value)}
          autoComplete="username"
          autoCapitalize="none"
          autoFocus
          required
        />
        <Field
          label="Password"
          type="password"
          value={password}
          onChange={(event) => setPassword(event.target.value)}
          autoComplete="current-password"
          required
        />
        <ProblemLine text={problem} />
        <button className="main" disabled={busy}>
          Sign in
        </button>
      </form>
    </main>
  );
}

function SetUp({ session, code, done }: { session: Session; code: string; done: () => void }) {
  const [password, setPassword] = useState('');
  const [again, setAgain] = useState('');
  const { busy, problem, run } = useAction(session);
  const different = again !== '' && again !== password;
  return (
    <main className="narrow">
      <form
        className="card"
        onSubmit={(event) => {
          event.preventDefault();
          if (again === password) {
            void run(() => session.setUp(code, password)).then((worked) => worked && done());
          }
        }}
      >
        <h1>Set your password</h1>
        <Field
          label="Password"
          hint="At least 12 characters"
          type="password"
          value={password}
          onChange={(event) => setPassword(event.target.value)}
          autoComplete="new-password"
          minLength={12}
          maxLength={128}
          autoFocus
          required
        />
        <Field
          label="Password again"
          type="password"
          value={again}
          onChange={(event) => setAgain(event.target.value)}
          autoComplete="new-password"
          required
        />
        <ProblemLine text={different ? 'The passwords differ.' : problem} />
        <div className="actions">
          <button className="main" disabled={busy || different}>
            Save and sign in
          </button>
          <button type="button" onClick={done}>
            Cancel
          </button>
        </div>
      </form>
    </main>
  );
}

function PasswordAgain({ session }: { session: Session }) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [password, setPassword] = useState('');
  const { busy, problem, run } = useAction(session);
  useEffect(() => dialog.current?.showModal(), []);
  return (
    <dialog
      ref={dialog}
      aria-labelledby="password-again"
      onCancel={(event) => {
        event.preventDefault();
        session.refusePassword();
      }}
    >
      <form
        className="stack"
        onSubmit={(event) => {
          event.preventDefault();
          void run(() => session.givePassword(password));
        }}
      >
        <h2 id="password-again">Enter your password again</h2>
        <Field
          label="Password"
          type="password"
          value={password}
          onChange={(event) => setPassword(event.target.value)}
          autoComplete="current-password"
          autoFocus
          required
        />
        <ProblemLine text={problem} />
        <div className="actions">
          <button className="main" disabled={busy}>
            Continue
          </button>
          <button type="button" onClick={() => session.refusePassword()}>
            Cancel
          </button>
        </div>
      </form>
    </dialog>
  );
}
