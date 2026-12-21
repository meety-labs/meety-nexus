import { useEffect, useState } from 'react';
import { Button, ErrorMessage, TextField } from '@meety-labs/ui';
import type { Client } from '../app';

/** An invitation that can still be used. */
type InvitationAnswer = NonNullable<Awaited<ReturnType<Client['checkInvitation']>>>;
import { timeText } from './texts';
import { useAction } from './useAction';

/**
 * The form to sign in. A code from the address is filled in, but not used before the person says
 * so. The fields are a draft of the form; signing in goes out through `onSignIn`.
 */
export function SignInForm({
  offeredCode,
  deviceName,
  onSignIn,
  busy,
  problem,
}: {
  offeredCode: string | null;
  /** A suggestion for the name of this device. */
  deviceName: string;
  /** Called inside the event. */
  onSignIn: (code: string, deviceName: string) => void;
  busy: boolean;
  problem: string;
}) {
  const [code, setCode] = useState(offeredCode ?? '');
  const [device, setDevice] = useState(deviceName);

  return (
    <form
      onSubmit={(event) => {
        event.preventDefault();
        onSignIn(code, device);
      }}
    >
      <h2>Sign in</h2>
      <TextField
        label="Code"
        value={code}
        onChange={(event) => setCode(event.target.value)}
        autoComplete="one-time-code"
        autoCapitalize="characters"
        spellCheck={false}
        autoFocus
        required
      />
      <TextField
        label="Name of this device"
        value={device}
        onChange={(event) => setDevice(event.target.value)}
        maxLength={64}
        required
      />
      <ErrorMessage>{problem}</ErrorMessage>
      <Button type="submit" variant="primary" disabled={busy}>
        Sign in
      </Button>
    </form>
  );
}

/** Asks for a code by e-mail. Whether somebody has the address is not told. */
export function CodeByEmail({
  onRequest,
  sent,
  busy,
  problem,
}: {
  onRequest: (address: string) => void;
  /** Where the last code was asked for. */
  sent: string | null;
  busy: boolean;
  problem: string;
}) {
  const [address, setAddress] = useState('');
  return (
    <form
      className="bymail"
      onSubmit={(event) => {
        event.preventDefault();
        onRequest(address);
      }}
    >
      <p>No code? Get one by e-mail.</p>
      <TextField
        label="E-mail address"
        type="email"
        value={address}
        onChange={(event) => setAddress(event.target.value)}
        autoComplete="email"
        required
      />
      <p role="status">{sent && `If ${sent} belongs to an account, a code is on its way.`}</p>
      <ErrorMessage>{problem}</ErrorMessage>
      <Button type="submit" disabled={busy}>
        Send code
      </Button>
    </form>
  );
}

/** Login names as the server takes them. */
const loginNamePattern = '[A-Za-z0-9][A-Za-z0-9._\\-]{1,31}';

/**
 * The form to make an account with an invitation. With an invitation from the address the code is
 * not shown; otherwise it is typed in.
 */
export function RegisterForm({
  invitation,
  deviceName,
  onRegister,
  onSignIn,
  busy,
  problem,
}: {
  /** From the address, and checked; `null` if the code has to be typed. */
  invitation: (InvitationAnswer & { code: string }) | null;
  deviceName: string;
  /** Called inside the event. */
  onRegister: (code: string, loginName: string, displayName: string, deviceName: string) => void;
  /** The person has an account already. */
  onSignIn: () => void;
  busy: boolean;
  problem: string;
}) {
  const [code, setCode] = useState(invitation?.code ?? '');
  const [login, setLogin] = useState('');
  const [name, setName] = useState('');
  const [device, setDevice] = useState(deviceName);
  return (
    <form
      onSubmit={(event) => {
        event.preventDefault();
        onRegister(code, login, name, device);
      }}
    >
      <h2>Create an account</h2>
      {invitation ? (
        <p>You are invited. The invitation works until {timeText(invitation.expiresAt)}.</p>
      ) : (
        <TextField
          label="Invitation code"
          value={code}
          onChange={(event) => setCode(event.target.value)}
          autoComplete="one-time-code"
          autoCapitalize="characters"
          spellCheck={false}
          autoFocus
          required
        />
      )}
      <TextField
        label="Login name"
        title="2 to 32 letters a–z, digits, dot, hyphen or underscore"
        value={login}
        onChange={(event) => setLogin(event.target.value)}
        pattern={loginNamePattern}
        autoComplete="username"
        autoCapitalize="none"
        spellCheck={false}
        autoFocus={invitation !== null}
        required
      />
      <TextField
        label="Display name"
        placeholder={login}
        value={name}
        onChange={(event) => setName(event.target.value)}
        autoComplete="name"
        maxLength={64}
      />
      <TextField
        label="Name of this device"
        value={device}
        onChange={(event) => setDevice(event.target.value)}
        maxLength={64}
        required
      />
      {invitation?.email && <p>Your account gets the address {invitation.email}.</p>}
      <ErrorMessage>{problem}</ErrorMessage>
      <Button type="submit" variant="primary" disabled={busy}>
        Create account
      </Button>
      <Button type="button" onClick={onSignIn}>
        I have an account
      </Button>
    </form>
  );
}

export function SignIn({ client, offeredCode }: { client: Client; offeredCode: string | null }) {
  const { busy, problem, run } = useAction();
  const email = useAction();
  const [byEmail, setByEmail] = useState(false);
  const [sent, setSent] = useState<string | null>(null);
  // An offered code may be an invitation: until that is known, neither form is shown.
  const [invitation, setInvitation] = useState<(InvitationAnswer & { code: string }) | null>(null);
  const [checking, setChecking] = useState(offeredCode !== null);
  const [registering, setRegistering] = useState(false);
  useEffect(() => {
    const stop = new AbortController();
    void client
      .signsInByEmail(stop.signal)
      .then((possible) => !stop.signal.aborted && setByEmail(possible));
    if (offeredCode) {
      void client.checkInvitation(offeredCode, stop.signal).then((found) => {
        if (!stop.signal.aborted) {
          setInvitation(found && { ...found, code: offeredCode });
          setRegistering(found !== null);
          setChecking(false);
        }
      });
    }
    return () => stop.abort();
  }, [client, offeredCode]);

  if (checking) {
    return <p role="status">Connecting…</p>;
  }
  if (registering) {
    return (
      <div className="signin">
        <RegisterForm
          invitation={invitation}
          deviceName={client.deviceName}
          onRegister={(code, login, name, device) =>
            void run(() => client.register(code, login, name, device))
          }
          onSignIn={() => setRegistering(false)}
          busy={busy}
          problem={problem}
        />
      </div>
    );
  }

  return (
    <div className="signin">
      <SignInForm
        offeredCode={offeredCode}
        deviceName={client.deviceName}
        onSignIn={(code, device) => void run(() => client.signIn(code, device))}
        busy={busy}
        problem={problem}
      />
      {byEmail && (
        <CodeByEmail
          onRequest={(address) =>
            void email.run(async () => {
              setSent(null);
              await client.requestSignInCode(address);
              setSent(address);
            })
          }
          sent={sent}
          busy={email.busy}
          problem={email.problem}
        />
      )}
      <Button onClick={() => setRegistering(true)}>Create an account with an invitation</Button>
    </div>
  );
}
