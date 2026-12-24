import { useEffect, useState, type ReactNode } from 'react';
import { Button, ErrorMessage } from '@meety-labs/ui';
import { isOver, type Call } from '../app';
import { againText, stateText, typeText } from './texts';
import type { CallAction, CallControls } from './useCallControls';

const actions: Record<CallAction, string> = {
  accept: 'Accept',
  decline: 'Decline',
  cancel: 'Cancel',
  'hang-up': 'Hang up',
};

function actionsFor(call: Call): CallAction[] {
  switch (call.state) {
    case 'connecting':
    case 'notified':
    case 'ringing':
      return call.role === 'caller' ? ['cancel'] : ['accept', 'decline'];
    case 'provisioning':
      return [call.role === 'caller' ? 'cancel' : 'hang-up'];
    case 'ready':
      return ['hang-up'];
    default:
      return [];
  }
}

/** The notice before the time limit, in milliseconds. */
const noticeAhead = 5 * 60 * 1000;

/** Whether the call's time limit is near; changes by itself when it comes near. */
function useEndsSoon(call: Call) {
  const endsAt = call.state === 'ready' ? call.endsAt : null;
  // The time limit for which the notice is due; a new one waits again.
  const [dueFor, setDueFor] = useState<number | null>(null);
  useEffect(() => {
    if (endsAt === null) {
      return undefined;
    }

    const timer = setTimeout(
      () => setDueFor(endsAt),
      Math.max(0, endsAt - noticeAhead - performance.now()),
    );
    return () => clearTimeout(timer);
  }, [endsAt]);
  return endsAt !== null && dueFor === endsAt;
}

/** A call: who, its state, and what can be done. Shows only what it is given. */
export function CallPanel({
  call,
  doubtful,
  connected,
  rings,
  floating,
  meeting,
  controls: { busy, problemFor, act, again, close, silence },
}: {
  call: Call;
  /** Nobody knows whether it goes on. */
  doubtful: boolean;
  connected: boolean;
  /** It can be heard here. */
  rings: boolean;
  /** Above the page, because the page shows something else. */
  floating?: boolean;
  /** How to get into the ready meeting on this device; it depends on where the client runs. */
  meeting: ReactNode;
  controls: CallControls;
}) {
  const { id, state, otherUser } = call;
  const endsSoon = useEndsSoon(call);

  return (
    <section className={floating ? 'callpanel floating' : 'callpanel'} aria-label={typeText(call)}>
      <p className="eyebrow">{typeText(call)}</p>
      <h2>{otherUser.displayName}</h2>
      <p role="status" className="state">
        {doubtful && !connected ? 'No connection' : stateText(call)}
      </p>
      {state === 'ready' && call.onThisDevice && (
        <>
          {meeting}
          <p className="note">Hanging up ends the meeting.</p>
        </>
      )}
      {endsSoon && <p className="note">The call ends in 5 minutes.</p>}
      <ErrorMessage>{problemFor(id)}</ErrorMessage>
      <div className="actions">
        {(doubtful ? [] : actionsFor(call)).map((action) => (
          <Button
            key={action}
            variant={action === 'accept' ? 'primary' : 'danger'}
            disabled={busy}
            onClick={() => act(id, action)}
          >
            {actions[action]}
          </Button>
        ))}
        {rings && <Button onClick={() => silence(id)}>Mute</Button>}
        {isOver(call) && (
          <>
            <Button variant="primary" disabled={busy || !connected} onClick={() => again(call)}>
              {againText(call)}
            </Button>
            <Button onClick={() => close(id)}>Close</Button>
          </>
        )}
      </div>
    </section>
  );
}
