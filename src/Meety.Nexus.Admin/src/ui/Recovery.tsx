import { useState } from 'react';
import type { Leftovers, Session } from '../api';
import { useLoaded } from './hooks';
import { Careful, PageTitle, ProblemLine } from './parts';
import { timeText } from './texts';

export function Recovery({ session }: { session: Session }) {
  return (
    <main>
      <PageTitle>Recovery</PageTitle>
      <Everybody session={session} />
      <CleanUp session={session} />
    </main>
  );
}

function Everybody({ session }: { session: Session }) {
  const [done, setDone] = useState('');
  return (
    <section className="card" aria-labelledby="everybody">
      <h2 id="everybody">Sign out everybody</h2>
      <p>If somebody may have stolen sign-ins. Administrators stay signed in.</p>
      <Careful
        label="Sign out everybody"
        effect="All devices of all users are signed out, all codes and invitations stop working and all calls end. Every user needs a new code."
        session={session}
        work={async () => {
          const { devices, users, invitations } = await session.requests.revokeAll();
          setDone(
            `Signed out ${devices} devices of ${users} users and withdrew ${invitations} invitations.`,
          );
        }}
      />
      <p role="status">{done}</p>
    </section>
  );
}

function CleanUp({ session }: { session: Session }) {
  const { value: found, problem, reload } = useLoaded(session, session.requests.leftovers);
  const [done, setDone] = useState('');
  const nothing =
    found !== null && found.calls + found.codes + found.sessions + found.requests === 0;
  return (
    <section className="card" aria-labelledby="cleanup">
      <h2 id="cleanup">Clean up after a restore</h2>
      <p>
        Removes temporary data of a backup. Users, devices, directories, the history and audit
        records stay, and so does what somebody has used since the last start.
      </p>
      <ProblemLine text={problem} />
      {found && (
        <>
          <p>
            {nothing
              ? `Nothing is left from before ${timeText(found.before)}.`
              : `From before ${timeText(found.before)}: ${text(found)}`}
          </p>
          {found.meetingsReady > 0 && (
            <p>{found.meetingsReady} of these calls have a meeting. People may be talking there.</p>
          )}
          <Careful
            label="Clean up"
            effect="The calls end, and the codes, invitations and sessions stop working."
            disabled={nothing}
            session={session}
            work={async () => {
              setDone(`Removed: ${text(await session.requests.cleanUp())}`);
              reload();
            }}
          />
        </>
      )}
      <p role="status">{done}</p>
    </section>
  );
}

const text = ({ calls, codes, sessions, requests }: Leftovers) =>
  `${calls} calls, ${codes} unused codes and invitations, ${sessions} sessions of administrators, ${requests} remembered starts of calls.`;
