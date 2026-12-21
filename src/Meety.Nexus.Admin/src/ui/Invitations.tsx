import { useCallback, useState } from 'react';
import type { InvitationInfo, InvitationsAnswer, NewInvitationAnswer, Session } from '../api';
import { useAction, useLoaded } from './hooks';
import { Field, PageTitle, ProblemLine } from './parts';
import { timeText, validities, validityText } from './texts';

const custom = 'custom';

/** For a `datetime-local` field: the time of this computer, without seconds. */
const localText = (time: number) => {
  const date = new Date(time - new Date(time).getTimezoneOffset() * 60_000);
  return date.toISOString().slice(0, 16);
};

export function Invitations({ session }: { session: Session }) {
  const load = useCallback(
    (signal: AbortSignal) => session.requests.invitations(signal),
    [session],
  );
  const { value, problem, reload } = useLoaded(session, load);
  const [created, setCreated] = useState<NewInvitationAnswer>();
  return (
    <main>
      <PageTitle>Invitations</PageTitle>
      <p>With an invitation, one person creates their own account.</p>
      {created && <Created answer={created} close={() => setCreated(undefined)} />}
      {value && (
        <NewInvitation
          session={session}
          settings={value}
          created={(answer) => {
            setCreated(answer);
            reload();
          }}
        />
      )}
      <ProblemLine text={problem} />
      {value ? (
        <List session={session} invitations={value.invitations} changed={reload} />
      ) : (
        !problem && <p>Loading…</p>
      )}
    </main>
  );
}

function NewInvitation({
  session,
  settings,
  created,
}: {
  session: Session;
  settings: InvitationsAnswer;
  created: (answer: NewInvitationAnswer) => void;
}) {
  const [email, setEmail] = useState('');
  const [note, setNote] = useState('');
  const [validity, setValidity] = useState(String(settings.defaultHours));
  const [until, setUntil] = useState('');
  const [bounds, setBounds] = useState({ min: '', max: '' });
  const { busy, problem, run } = useAction(session);
  return (
    <form
      className="card"
      aria-labelledby="new-invitation"
      onSubmit={(event) => {
        event.preventDefault();
        void run(async () => {
          const expiresAt =
            validity === custom
              ? new Date(until).toISOString()
              : new Date(Date.now() + Number(validity) * 3_600_000).toISOString();
          created(await session.requests.createInvitation({ expiresAt, email, note }));
          setEmail('');
          setNote('');
        });
      }}
    >
      <h2 id="new-invitation">New invitation</h2>
      <div className="line">
        <Field
          label="E-mail (optional)"
          hint={
            settings.mail
              ? 'Gets the link and QR code. The account gets this address.'
              : 'Mail is off. Pass on the link or QR code.'
          }
          type="email"
          value={email}
          onChange={(event) => setEmail(event.target.value)}
          disabled={!settings.mail}
          autoComplete="off"
        />
        <Field
          label="Note (optional)"
          hint="Whom it is for. Only administrators see it."
          value={note}
          onChange={(event) => setNote(event.target.value)}
          autoComplete="off"
          maxLength={64}
        />
        <label>
          Valid for
          <select
            value={validity}
            onChange={(event) => {
              const now = Date.now();
              setBounds({
                min: localText(now + 15 * 60_000),
                max: localText(now + settings.longestHours * 3_600_000),
              });
              setValidity(event.target.value);
            }}
          >
            {validities(settings.defaultHours, settings.longestHours).map((hours) => (
              <option key={hours} value={hours}>
                {validityText(hours)}
              </option>
            ))}
            <option value={custom}>Until…</option>
          </select>
        </label>
        {validity === custom && (
          <Field
            label="Valid until"
            type="datetime-local"
            value={until}
            onChange={(event) => setUntil(event.target.value)}
            min={bounds.min}
            max={bounds.max}
            required
          />
        )}
        <button className="main" disabled={busy}>
          {email ? 'Create and send' : 'Create'}
        </button>
      </div>
      <ProblemLine text={problem} />
    </form>
  );
}

/** The code and link are only here. They are gone as soon as somebody leaves the page. */
function Created({ answer, close }: { answer: NewInvitationAnswer; close: () => void }) {
  const [copied, setCopied] = useState('');
  const { invitation, url, code, qrCode } = answer;
  return (
    <section className="card invitation" aria-labelledby="created">
      <h2 id="created">Invitation created</h2>
      {invitation.email && <p role="status">A mail with the link goes to {invitation.email}.</p>}
      <img src={qrCode} alt="QR code of the link" width="232" height="232" />
      <p>
        <code>{url}</code>
      </p>
      <div className="actions">
        <button
          onClick={() =>
            void navigator.clipboard.writeText(url).then(
              () => setCopied('Copied.'),
              () => setCopied('Could not copy. Select the link instead.'),
            )
          }
        >
          Copy link
        </button>
        <a className="button" href={qrCode} download="nexus-invitation.png">
          Download QR code
        </a>
        <button onClick={close}>Done</button>
      </div>
      <p role="status">{copied}</p>
      <p>
        Or the code <code className="code">{code}</code> under “Create an account”.
      </p>
      <p>Shown only now. Works once, until {timeText(invitation.expiresAt)}.</p>
    </section>
  );
}

function stateText(invitation: InvitationInfo) {
  switch (invitation.state) {
    case 'open':
      return `Open until ${timeText(invitation.expiresAt)}`;
    case 'used':
      return invitation.loginName ? null : 'Used; account deleted';
    case 'expired':
      return `Expired ${timeText(invitation.expiresAt)}`;
    case 'withdrawn':
      return `Withdrawn ${invitation.withdrawnAt ? timeText(invitation.withdrawnAt) : ''}`.trim();
  }
}

function List({
  session,
  invitations,
  changed,
}: {
  session: Session;
  invitations: InvitationInfo[];
  changed: () => void;
}) {
  const { busy, problem, run } = useAction(session);
  if (invitations.length === 0) {
    return <p>No invitations yet.</p>;
  }
  return (
    <section className="card">
      <table>
        <thead>
          <tr>
            <th>Created</th>
            <th>For</th>
            <th>State</th>
            <th>
              <span className="hidden">Actions</span>
            </th>
          </tr>
        </thead>
        <tbody>
          {invitations.map((invitation) => (
            <tr key={invitation.id}>
              <td>{timeText(invitation.createdAt)}</td>
              <td>{[invitation.email, invitation.note].filter(Boolean).join(', ') || '–'}</td>
              <td>
                {stateText(invitation) ?? (
                  <>
                    Used by <a href={`#/users/${invitation.userId}`}>{invitation.loginName}</a>
                  </>
                )}
              </td>
              <td>
                {invitation.state === 'open' && (
                  <button
                    disabled={busy}
                    onClick={() =>
                      void run(() => session.requests.withdrawInvitation(invitation.id)).then(
                        changed,
                      )
                    }
                  >
                    Withdraw
                  </button>
                )}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      <ProblemLine text={problem} />
    </section>
  );
}
