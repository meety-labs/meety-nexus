import { useRef, useState } from 'react';
import { Button, ErrorMessage, ItemRow, SectionHeading, Switch, TextField } from '@meety-labs/ui';
import type { Client, OwnAccount } from '../app';
import { PersonAvatar } from './PersonAvatar';
import { smallPicture } from './smallPicture';
import { useAction, useLatest } from './useAction';

/** The own account: picture, e-mail address, the location in photos, and whether contacts see the
 * user connected. Shows
 * only what it is given. */
function AccountView({
  own: { user, email, emailToConfirm, showsPresence, removesPhotoLocation, features },
  canChange,
  onPicture,
  onGravatar,
  onRemovePicture,
  pictureProblem,
  editingEmail,
  onEditEmail,
  onRequestEmail,
  onConfirmEmail,
  onWithdrawEmail,
  onRemoveEmail,
  emailProblem,
  onShowPresence,
  presenceProblem,
  onRemovePhotoLocation,
  photoProblem,
}: {
  own: OwnAccount;
  canChange: boolean;
  onPicture: (file: File) => void;
  onGravatar: () => void;
  onRemovePicture: () => void;
  pictureProblem: string;
  /** The form for another address is open. */
  editingEmail: boolean;
  onEditEmail: (editing: boolean) => void;
  onRequestEmail: (address: string) => void;
  onConfirmEmail: (code: string) => void;
  /** The present address stays. */
  onWithdrawEmail: () => void;
  onRemoveEmail: () => void;
  emailProblem: string;
  onShowPresence: (shows: boolean) => void;
  presenceProblem: string;
  onRemovePhotoLocation: (remove: boolean) => void;
  photoProblem: string;
}) {
  const file = useRef<HTMLInputElement>(null);
  const waiting = emailToConfirm !== null && !editingEmail;

  return (
    <section aria-labelledby="account">
      <SectionHeading id="account">Account</SectionHeading>
      <ItemRow
        leading={<PersonAvatar person={user} />}
        title="Picture"
        meta="Everybody with an account can see it."
        trailing={
          <span className="buttons">
            <input
              ref={file}
              type="file"
              accept="image/*"
              hidden
              aria-label="Picture file"
              onChange={({ target }) => {
                const chosen = target.files?.[0];
                target.value = ''; // The same file again is a new choice.
                if (chosen) {
                  onPicture(chosen);
                }
              }}
            />
            <Button disabled={!canChange} onClick={() => file.current?.click()}>
              Choose
            </Button>
            {features.gravatar && email && (
              <Button disabled={!canChange} onClick={onGravatar}>
                Use Gravatar
              </Button>
            )}
            {user.picture && (
              <Button disabled={!canChange} aria-label="Remove picture" onClick={onRemovePicture}>
                Remove
              </Button>
            )}
          </span>
        }
        below={pictureProblem && <ErrorMessage>{pictureProblem}</ErrorMessage>}
      />
      {(features.email || email) && (
        <ItemRow
          title="E-mail"
          meta={email ?? 'Only for codes from this server. Nobody else sees it.'}
          trailing={
            !editingEmail &&
            !waiting && (
              <>
                {features.email && (
                  <Button
                    disabled={!canChange}
                    aria-label={email ? 'Change e-mail' : 'Add e-mail'}
                    onClick={() => onEditEmail(true)}
                  >
                    {email ? 'Change' : 'Add'}
                  </Button>
                )}
                {email && (
                  <Button disabled={!canChange} aria-label="Remove e-mail" onClick={onRemoveEmail}>
                    Remove
                  </Button>
                )}
              </>
            )
          }
          below={
            (editingEmail || waiting || emailProblem) && (
              <>
                {editingEmail && (
                  <OneField
                    label="E-mail address"
                    type="email"
                    autoComplete="email"
                    submit="Send code"
                    canSubmit={canChange}
                    onSubmit={onRequestEmail}
                    onCancel={() => onEditEmail(false)}
                  />
                )}
                {waiting && (
                  <>
                    <p role="status">A code is on its way to {emailToConfirm}.</p>
                    <OneField
                      label="Code"
                      autoComplete="one-time-code"
                      submit="Confirm"
                      canSubmit={canChange}
                      onSubmit={onConfirmEmail}
                      onCancel={onWithdrawEmail}
                    />
                  </>
                )}
                <ErrorMessage>{emailProblem}</ErrorMessage>
              </>
            )
          }
        />
      )}
      {features.attachments && removesPhotoLocation !== undefined && (
        <ItemRow
          title="Remove location from photos"
          labelFor="photo-location"
          meta="JPEG, PNG and WebP. Other files are sent as they are."
          trailing={
            <Switch
              id="photo-location"
              checked={removesPhotoLocation}
              disabled={!canChange}
              onChange={({ target }) => onRemovePhotoLocation(target.checked)}
            />
          }
          below={photoProblem && <ErrorMessage>{photoProblem}</ErrorMessage>}
        />
      )}
      {features.presence && (
        <ItemRow
          title="Show when I am connected"
          labelFor="presence"
          meta="To contacts who have saved you too."
          trailing={
            <Switch
              id="presence"
              checked={showsPresence}
              disabled={!canChange}
              onChange={({ target }) => onShowPresence(target.checked)}
            />
          }
          below={presenceProblem && <ErrorMessage>{presenceProblem}</ErrorMessage>}
        />
      )}
    </section>
  );
}

/** One value in a row. It is a draft of the form until it is sent. */
function OneField({
  label,
  type,
  autoComplete,
  submit,
  canSubmit,
  onSubmit,
  onCancel,
}: {
  label: string;
  type?: 'email';
  autoComplete: string;
  submit: string;
  canSubmit: boolean;
  onSubmit: (value: string) => void;
  onCancel: () => void;
}) {
  const [value, setValue] = useState('');
  return (
    <form
      className="line"
      onSubmit={(event) => {
        event.preventDefault();
        onSubmit(value);
      }}
    >
      <TextField
        label={label}
        type={type}
        value={value}
        onChange={({ target }) => setValue(target.value)}
        autoComplete={autoComplete}
        spellCheck={false}
        autoFocus
        required
      />
      <Button type="submit" variant="primary" disabled={!canSubmit}>
        {submit}
      </Button>
      <Button onClick={onCancel}>Cancel</Button>
    </form>
  );
}

/** What the page needs from the client. Pictures and addresses change one at a time. */
export function Account({
  client,
  own,
  connected,
}: {
  client: Client;
  own: OwnAccount;
  connected: boolean;
}) {
  const picture = useAction();
  const email = useAction();
  const presence = useLatest();
  const photo = useLatest();
  const [editingEmail, setEditingEmail] = useState(false);
  const send = async (file: Blob) => client.setPicture(await smallPicture(file));

  return (
    <AccountView
      own={own}
      canChange={connected && !picture.busy && !email.busy}
      onPicture={(file) => void picture.run(() => send(file))}
      onGravatar={() => void picture.run(async () => send(await client.gravatar()))}
      onRemovePicture={() => void picture.run(client.removePicture)}
      pictureProblem={picture.problem}
      editingEmail={editingEmail}
      onEditEmail={setEditingEmail}
      onRequestEmail={(address) =>
        void email.run(() => client.requestEmail(address).then(() => setEditingEmail(false)))
      }
      onConfirmEmail={(code) => void email.run(() => client.confirmEmail(code))}
      onWithdrawEmail={() => void email.run(client.withdrawEmail)}
      onRemoveEmail={() => void email.run(client.removeEmail)}
      emailProblem={email.problem}
      onShowPresence={(shows) => void presence.run(() => client.showPresence(shows))}
      presenceProblem={presence.problem}
      onRemovePhotoLocation={(remove) => void photo.run(() => client.removePhotoLocation(remove))}
      photoProblem={photo.problem}
    />
  );
}
