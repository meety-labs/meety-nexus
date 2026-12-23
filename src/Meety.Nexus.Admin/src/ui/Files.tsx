import { useCallback, useState } from 'react';
import type { AttachmentState, FileStatus, Session, SweepOutcome } from '../api';
import { useAction, useLoaded } from './hooks';
import { Careful, PageTitle, ProblemLine } from './parts';
import { notAvailable, sizeText, timeText } from './texts';

const every = 30_000;

/** Files in messages: what the store holds, its checks, and what is set aside. Never names or content of files. */
export function Files({ session }: { session: Session }) {
  const { value: files, problem, reload } = useLoaded(session, session.requests.files, every);
  return (
    <main>
      <PageTitle>Files</PageTitle>
      <ProblemLine text={problem} />
      {files ? (
        <Parts session={session} files={files} reload={reload} />
      ) : (
        !problem && <p>Loading…</p>
      )}
    </main>
  );
}

function Parts({
  session,
  files,
  reload,
}: {
  session: Session;
  files: FileStatus;
  reload: () => void;
}) {
  const { enabled, available, problem, space, states, quarantine, sweep, settings } = files;
  const usable = enabled && available;
  return (
    <>
      <div className="tiles">
        <section className="card" aria-label="Store">
          <h2>Store</h2>
          <p className={usable ? 'good' : 'problem'}>
            {!enabled ? 'Switched off' : available ? 'In use' : `Not available: ${problem}`}
          </p>
          <dl>
            <div>
              <dt>Free</dt>
              <dd>
                {space
                  ? `${sizeText(space.freeBytes)} of ${sizeText(space.totalBytes)}`
                  : notAvailable}
              </dd>
            </div>
            <div>
              <dt>Largest file</dt>
              <dd>{sizeText(settings.maxFileBytes)}</dd>
            </div>
            <div>
              <dt>Room per user</dt>
              <dd>{sizeText(settings.quotaPerUserBytes)}</dd>
            </div>
          </dl>
        </section>
        <section className="card" aria-label="Files by state">
          <h2>Files</h2>
          {states.length === 0 ? (
            <p>None yet.</p>
          ) : (
            <table className="numbers">
              <tbody>
                {states.map(({ state, count, bytes }) => (
                  <tr key={state}>
                    <td>{stateTexts[state]}</td>
                    <td>{count}</td>
                    <td>{sizeText(bytes)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </section>
        <section className="card" aria-label="Checks">
          <h2>Checks</h2>
          {sweep.pausedSince && (
            <p className="problem">
              Unknown files wait for you since {timeText(sweep.pausedSince)}.
            </p>
          )}
          <dl>
            <div>
              <dt>Not checked in {settings.verifyDays} days</dt>
              <dd>{files.unchecked}</dd>
            </div>
            <div>
              <dt>Oldest check</dt>
              <dd>{files.oldestCheckAt ? timeText(files.oldestCheckAt) : 'None yet'}</dd>
            </div>
            <div>
              <dt>Last sweep</dt>
              <dd>
                {sweep.sweptAt && sweep.last
                  ? `${timeText(sweep.sweptAt)}: ${sweepText(sweep.last)}`
                  : 'None yet'}
              </dd>
            </div>
            <div>
              <dt>Set aside</dt>
              <dd>
                {quarantine
                  ? `${quarantine.count} (${sizeText(quarantine.bytes)})${quarantine.oldestAt ? `, oldest ${timeText(quarantine.oldestAt)}` : ''}`
                  : notAvailable}
              </dd>
            </div>
          </dl>
        </section>
      </div>

      {usable && (
        <>
          <Verify session={session} reload={reload} />
          <Sweep
            session={session}
            reload={reload}
            waiting={sweep.pausedSince !== null}
            graceHours={settings.graceHours}
          />
          <Quarantine
            session={session}
            reload={reload}
            count={quarantine?.count ?? 0}
            days={settings.quarantineDays}
          />
        </>
      )}

      <section className="card" aria-labelledby="most">
        <h2 id="most">Most space</h2>
        {files.topUsers.length === 0 ? (
          <p>Nobody has files.</p>
        ) : (
          <table>
            <thead>
              <tr>
                <th>User</th>
                <th>Files</th>
                <th>Size</th>
              </tr>
            </thead>
            <tbody>
              {files.topUsers.map((user) => (
                <tr key={user.userId}>
                  <td>
                    <a href={`#/users/${user.userId}`}>{user.displayName}</a> ({user.loginName})
                  </td>
                  <td>{user.files}</td>
                  <td>{sizeText(user.bytes)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </section>
    </>
  );
}

function Verify({ session, reload }: { session: Session; reload: () => void }) {
  const [done, setDone] = useState('');
  const [processed, setProcessed] = useState(0);
  const { busy, problem, run } = useAction(session);
  const check = (lostOnly: boolean) =>
    void run(async () => {
      setDone('');
      setProcessed(0);
      const { checked, lost, found } = await session.requests.verifyFiles(lostOnly, setProcessed);
      setDone(`Checked ${checked}: ${lost} lost, ${found} found again.`);
      reload();
    });
  return (
    <section className="card" aria-labelledby="verify">
      <h2 id="verify">Check files</h2>
      <p>
        Nexus checks every file by itself within a week. A file whose bytes are missing is shown as
        lost; it is ready again when they are back.
      </p>
      <div className="actions">
        <button disabled={busy} onClick={() => check(false)}>
          Check all
        </button>
        <button disabled={busy} onClick={() => check(true)}>
          Check lost ones
        </button>
      </div>
      <p role="status">{busy ? `Checking… ${processed}` : done}</p>
      <ProblemLine text={problem} />
    </section>
  );
}

function Sweep({
  session,
  reload,
  waiting,
  graceHours,
}: {
  session: Session;
  reload: () => void;
  waiting: boolean;
  graceHours: number;
}) {
  const [counted, setCounted] = useState<SweepOutcome | null>(null);
  const [done, setDone] = useState('');
  const { busy, problem, run } = useAction(session);
  const count = useCallback(
    () =>
      void run(async () => {
        setDone('');
        setCounted(await session.requests.sweepFiles(true));
      }),
    [run, session],
  );
  const many = counted !== null && counted.tripped;
  const sweep = async (force: boolean) => {
    const outcome = await session.requests.sweepFiles(false, force);
    setCounted(null);
    setDone(
      outcome.tripped ? `Nothing moved: ${sweepText(outcome)}` : `Set aside ${outcome.moved}.`,
    );
    reload();
  };
  return (
    <section className="card" aria-labelledby="sweep">
      <h2 id="sweep">Unknown files</h2>
      <p>
        Files in the store that no message has, older than {graceHours} hours: after a restore of an
        older database, for example. Once a day Nexus sets them aside by itself, unless there are
        many
        {waiting ? ' or the database was restored' : ''}.
      </p>
      <div className="actions">
        <button disabled={busy} onClick={count}>
          Count
        </button>
      </div>
      {counted && (
        <>
          <p>{sweepText(counted)}</p>
          {many && (
            <p className="problem">
              That is many. Check that Nexus uses the right database before setting them aside.
            </p>
          )}
          {counted.orphans > 0 && (
            <Careful
              label="Set aside"
              effect={`${counted.orphans} files are moved aside. They can be put back for a while.`}
              session={session}
              work={() => sweep(many)}
            />
          )}
        </>
      )}
      <p role="status">{done}</p>
      <ProblemLine text={problem} />
    </section>
  );
}

function Quarantine({
  session,
  reload,
  count,
  days,
}: {
  session: Session;
  reload: () => void;
  count: number;
  days: number;
}) {
  const [done, setDone] = useState('');
  const { busy, problem, run } = useAction(session);
  return (
    <section className="card" aria-labelledby="aside">
      <h2 id="aside">Set aside</h2>
      <p>
        {count === 0 ? 'Nothing is set aside.' : `${count} files are set aside.`} They are deleted
        after {days} days.
      </p>
      <div className="actions">
        <button
          disabled={busy || count === 0}
          onClick={() =>
            void run(async () => {
              const { restored, found } = await session.requests.restoreFiles();
              setDone(`Put back ${restored}; ${found} lost files are ready again.`);
              reload();
            })
          }
        >
          Put back
        </button>
      </div>
      <Careful
        label="Delete now"
        effect="Everything set aside is deleted at once. It cannot be put back."
        disabled={count === 0}
        session={session}
        work={async () => {
          const { deleted } = await session.requests.emptyQuarantine();
          setDone(`Deleted ${deleted}.`);
          reload();
        }}
      />
      <p role="status">{done}</p>
      <ProblemLine text={problem} />
    </section>
  );
}

const stateTexts: Record<AttachmentState, string> = {
  uploading: 'Uploading',
  ready: 'Ready',
  deleting: 'Being deleted',
  lost: 'Lost',
};

const sweepText = ({ listed, orphans, moved, tripped }: SweepOutcome) =>
  `${listed} files, ${orphans} unknown, ${moved} set aside${tripped ? ', stopped: too many' : ''}`;
