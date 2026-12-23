import { useState, type ReactNode } from 'react';
import type { CallState, MeetingRequestResult, OutcomeCount, Session, Status } from '../api';
import { useAction, useLoaded } from './hooks';
import { Field, PageTitle, ProblemLine } from './parts';
import { durationText, mailTexts, notAvailable, sizeText, stateTexts, timeText } from './texts';

const every = 5_000;

export function Overview({ session }: { session: Session }) {
  const { value: status, problem } = useLoaded(session, session.requests.status, every);
  return (
    <main>
      <PageTitle>Overview</PageTitle>
      <ProblemLine text={problem} />
      {status ? <Parts session={session} status={status} /> : !problem && <p>Loading…</p>}
    </main>
  );
}

function Parts({
  session,
  status: { server, database, accounts, calls, meety, mail },
}: {
  session: Session;
  status: Status;
}) {
  const failed =
    mail.lastFailure && !(mail.lastSentAt && mail.lastSentAt > mail.lastFailure.at)
      ? mail.lastFailure
      : null;
  return (
    <>
      <div className="tiles">
        <Part
          title="Nexus"
          good={server.ready}
          state={server.ready ? 'Ready' : 'Not ready: calls do not work'}
          values={[
            ['Version', `${server.version}${server.commit ? ` (${server.commit})` : ''}`],
            ['Running for', durationText(server.startedAt)],
            [
              'Processor',
              server.processorPercent === null ? notAvailable : `${server.processorPercent} %`,
            ],
            [
              'Memory',
              sizeText(server.memoryBytes) +
                (server.memoryLimitBytes === null
                  ? ''
                  : ` of ${sizeText(server.memoryLimitBytes)}`),
            ],
            ['Open event streams', server.openStreams],
          ]}
        />
        <Part
          title="Database"
          good={database !== null}
          state={database ? 'Answers' : notAvailable}
          values={
            database && [
              ['Answer time', `${database.answerMilliseconds} ms`],
              ['PostgreSQL', database.version],
              ['Size', sizeText(database.sizeBytes)],
              ['Connections', `${database.connections} of ${database.maxConnections}`],
              ['Checked', timeText(database.checkedAt)],
            ]
          }
        />
        <Part
          title="Meety"
          good={Boolean(meety?.reachable && meety.integrationApi !== false && !meety.updateTo)}
          state={
            !meety
              ? notAvailable
              : !meety.reachable
                ? 'Does not answer'
                : meety.integrationApi === false
                  ? 'Integration API is off'
                  : meety.updateTo
                    ? `Too old: update to ${meety.updateTo}`
                    : 'Answers'
          }
          values={
            meety && [
              ['Version', meety.version ?? notAvailable],
              [
                'Integration API',
                meety.integrationApi === null ? notAvailable : meety.integrationApi ? 'On' : 'Off',
              ],
              [
                'Last request',
                meety.lastRequest
                  ? `${requestTexts[meety.lastRequest.result]}, ${timeText(meety.lastRequest.at)}`
                  : 'None since the start',
              ],
              ['Checked', timeText(meety.checkedAt)],
            ]
          }
        />
        <Part
          title="Mail"
          good={mail.on && !failed}
          state={mail.on ? (failed ? mailTexts[failed.failure] : 'On') : undefined}
          values={
            mail.on
              ? [
                  [
                    'Last sent',
                    mail.lastSentAt ? timeText(mail.lastSentAt) : 'None since the start',
                  ],
                  ...(mail.lastFailure
                    ? [['Last failure', timeText(mail.lastFailure.at)] as const]
                    : []),
                ]
              : null
          }
        >
          {mail.on ? <TestMail session={session} /> : <p>Off: no mail server is set.</p>}
        </Part>
        <Part
          title="Users and devices"
          state={accounts ? undefined : notAvailable}
          values={
            accounts && [
              ['Active users', accounts.users],
              ['Disabled users', accounts.disabledUsers],
              ['Removed users', accounts.removedUsers],
              ['Devices', accounts.devices],
              ['Connected now', accounts.connectedDevices],
            ]
          }
        />
      </div>

      <section className="card" aria-labelledby="now">
        <h2 id="now">Calls now{calls && `: ${calls.currentCount}`}</h2>
        {!calls && <p>{notAvailable}</p>}
        {calls && calls.current.length > 0 && (
          <table>
            <thead>
              <tr>
                <th>From</th>
                <th>To</th>
                <th>Type</th>
                <th>State</th>
                <th>Started</th>
                <th>ID</th>
              </tr>
            </thead>
            <tbody>
              {calls.current.map((call) => (
                <tr key={call.id}>
                  <td>{call.caller}</td>
                  <td>{call.recipient}</td>
                  <td>{call.type === 'video' ? 'Video' : 'Audio'}</td>
                  <td>{stateTexts[call.state]}</td>
                  <td>{durationText(call.startedAt)} ago</td>
                  <td>
                    <code>{call.id}</code>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
        <small>Nexus does not know who is in a meeting, or how good sound and picture are.</small>
      </section>

      <section className="card" aria-labelledby="past">
        <h2 id="past">Calls that are over</h2>
        {calls ? <Outcomes day={calls.lastDay} week={calls.lastWeek} /> : <p>{notAvailable}</p>}
      </section>
    </>
  );
}

const requestTexts: Record<MeetingRequestResult, string> = {
  created: 'Meeting created',
  noFreeMeeting: 'No free meeting',
  unavailable: 'Failed',
};

function Part({
  title,
  state,
  good,
  values,
  children,
}: {
  title: string;
  state?: string;
  good?: boolean;
  values: (readonly [string, string | number])[] | null;
  children?: ReactNode;
}) {
  return (
    <section className="card" aria-label={title}>
      <h2>{title}</h2>
      {state && <p className={good ? 'good' : 'problem'}>{state}</p>}
      {values && (
        <dl>
          {values.map(([name, value]) => (
            <div key={name}>
              <dt>{name}</dt>
              <dd>{value}</dd>
            </div>
          ))}
        </dl>
      )}
      {children}
    </section>
  );
}

function TestMail({ session }: { session: Session }) {
  const [address, setAddress] = useState('');
  const [result, setResult] = useState('');
  const { busy, problem, run } = useAction(session);
  return (
    <form
      className="line"
      aria-label="Test mail"
      onSubmit={(event) => {
        event.preventDefault();
        setResult('');
        void run(async () => {
          const { failure } = await session.requests.testMail(address);
          setResult(failure ? mailTexts[failure] : 'The mail server has taken it.');
        });
      }}
    >
      <Field
        label="Send a test mail to"
        type="email"
        value={address}
        onChange={(event) => setAddress(event.target.value)}
        required
      />
      <button disabled={busy}>Send</button>
      <p role="status">{result}</p>
      <ProblemLine text={problem} />
    </form>
  );
}

function Outcomes({ day, week }: { day: OutcomeCount[]; week: OutcomeCount[] }) {
  const count = (counts: OutcomeCount[], outcome: CallState) =>
    counts.find((one) => one.outcome === outcome)?.count ?? 0;
  const sum = (counts: OutcomeCount[]) => counts.reduce((all, one) => all + one.count, 0);
  return (
    <table className="numbers">
      <thead>
        <tr>
          <th>Outcome</th>
          <th>24 hours</th>
          <th>7 days</th>
        </tr>
      </thead>
      <tbody>
        {week.map(({ outcome }) => (
          <tr key={outcome}>
            <td>{stateTexts[outcome]}</td>
            <td>{count(day, outcome)}</td>
            <td>{count(week, outcome)}</td>
          </tr>
        ))}
      </tbody>
      <tfoot>
        <tr>
          <th>All</th>
          <td>{sum(day)}</td>
          <td>{sum(week)}</td>
        </tr>
      </tfoot>
    </table>
  );
}
