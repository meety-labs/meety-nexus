import { useEffect, useState } from 'react';
import { Button, ErrorMessage } from '@meety-labs/ui';
import type { ActionResult, ElsewhereLink } from '../app';
import { QrCode } from './QrCode';

/** A personal link to the meeting for another browser, as text and QR code, on request only. It goes
 * when it expires; it stays only in memory. */
export function AnotherDevice({
  ask,
  copy,
}: {
  ask: () => Promise<ElsewhereLink | ActionResult>;
  copy: (text: string) => Promise<void>;
}) {
  const [shown, setShown] = useState<ElsewhereLink | null>(null);
  const [problem, setProblem] = useState('');
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (!shown) {
      return undefined;
    }
    const timer = setTimeout(() => setShown(null), shown.expiresInSeconds * 1000);
    return () => clearTimeout(timer);
  }, [shown]);

  const show = () => {
    setBusy(true);
    setProblem('');
    ask()
      .then((answer) => {
        if ('url' in answer) {
          setShown(answer);
        } else {
          setProblem('Not possible now.');
        }
      })
      .catch(() => setProblem('Not possible now. Try again.'))
      .finally(() => setBusy(false));
  };

  return shown ? (
    <div className="offer" role="group" aria-label="Join from another device">
      <p>Scan this or open the link on the other device.</p>
      <QrCode text={shown.url} label="QR code of the link" />
      <p>
        <small>{`Anyone with this link can join as you for ${Math.round(shown.expiresInSeconds / 60)} minutes.`}</small>
      </p>
      <ErrorMessage>{problem}</ErrorMessage>
      <div className="actions start">
        <Button onClick={() => void copy(shown.url).catch(() => setProblem('Not copied.'))}>
          Copy link
        </Button>
        <Button onClick={() => setShown(null)}>Hide</Button>
      </div>
    </div>
  ) : (
    <>
      <ErrorMessage>{problem}</ErrorMessage>
      <Button disabled={busy} onClick={show}>
        Join from another device
      </Button>
    </>
  );
}
