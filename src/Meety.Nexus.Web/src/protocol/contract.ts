import type {
  AccountAnswer,
  ActionAnswer,
  CallAnswer,
  CallState,
  ContactAnswer,
  HistoryAnswer,
  InvitationAnswer,
  MeetingAnswer as Meeting,
  OwnCodeAnswer,
  OwnDeviceAnswer,
  PastCallAnswer,
  Person,
  SettingsAnswer,
  SignInAnswer,
  SituationAnswer,
} from './generated';

/** Checks at run time that answers which change the state of the client have the shape of the
 * published description. Generated types alone check nothing. Fields that this version does not
 * know are welcome: the server may add some. */

/** A state that this version does not know is welcome too: a newer server may add one. The client
 * treats it as "nothing to do" instead of refusing the whole answer. */
const isState = (value: unknown): value is CallState =>
  typeof value === 'string' && value.length > 0 && value.length <= 32;

export const isObject = (value: unknown): value is Record<string, unknown> =>
  typeof value === 'object' && value !== null && !Array.isArray(value);

const isId = (value: unknown) =>
  typeof value === 'string' && value.length > 0 && value.length <= 64;

export const isCounter = (value: unknown): value is number =>
  typeof value === 'number' && Number.isSafeInteger(value) && value >= 0;

const isOneOf = (value: unknown, known: readonly unknown[]) => known.includes(value);

const isTextOrNull = (value: unknown) =>
  value === null || value === undefined || typeof value === 'string';

/** Servers before 0.5 have no pictures. */
export function isPerson(value: unknown): value is Person {
  return (
    isObject(value) &&
    isId(value.id) &&
    typeof value.displayName === 'string' &&
    typeof value.loginName === 'string' &&
    isTextOrNull(value.picture)
  );
}

export const isContact = (value: unknown): value is ContactAnswer =>
  isPerson(value) && typeof (value as ContactAnswer).canCall === 'boolean';

export const isOwnDevice = (value: unknown): value is OwnDeviceAnswer =>
  isObject(value) &&
  isId(value.id) &&
  typeof value.name === 'string' &&
  typeof value.current === 'boolean' &&
  typeof value.connected === 'boolean' &&
  typeof value.enrolledAt === 'string' &&
  typeof value.lastContactAt === 'string';

export const isNewCode = (value: unknown): value is OwnCodeAnswer =>
  isObject(value) &&
  typeof value.code === 'string' &&
  typeof value.url === 'string' &&
  isCounter(value.secondsLeft);

/** `{ [name]: [...] }`, where every item fits. */
export const isListOf =
  <N extends string, T>(name: N, fits: (item: unknown) => item is T) =>
  (value: unknown): value is Record<N, T[]> => {
    const items = isObject(value) ? value[name] : null;
    return Array.isArray(items) && items.every(fits);
  };

export const isIdText = (value: unknown): value is string => isId(value);

export function isAccount(value: unknown): value is AccountAnswer {
  if (!isObject(value)) {
    return false;
  }
  const { user, email, emailToConfirm, showsPresence, features } = value;
  return (
    isPerson(user) &&
    isTextOrNull(email) &&
    isTextOrNull(emailToConfirm) &&
    typeof showsPresence === 'boolean' &&
    isObject(features) &&
    ['email', 'gravatar', 'presence', 'meetings'].every(
      (name) => typeof features[name] === 'boolean',
    ) &&
    // Servers before 0.4.5 do not know it.
    (features.invitations === undefined || typeof features.invitations === 'boolean')
  );
}

export const isPictureVersion = (value: unknown): value is { picture: string } =>
  isObject(value) && typeof value.picture === 'string';

export const isLink = (value: unknown): value is { url: string } =>
  isObject(value) && typeof value.url === 'string' && /^https?:\/\//.test(value.url);

export function isMeeting(value: unknown): value is Meeting {
  if (!isLink(value)) {
    return false;
  }
  const { startsAt, endsAt, mailedTo } = value as Record<string, unknown>;
  return (
    [startsAt, endsAt].every((time) => time == null || typeof time === 'string') &&
    (mailedTo == null ||
      (Array.isArray(mailedTo) && mailedTo.every((to: unknown) => typeof to === 'string')))
  );
}

export const isSignInWays = (value: unknown): value is { byEmail: boolean } =>
  isObject(value) && typeof value.byEmail === 'boolean';

export const isInvitation = (value: unknown): value is InvitationAnswer =>
  isObject(value) && typeof value.expiresAt === 'string' && isTextOrNull(value.email);

export function isIdentity(value: unknown): value is SignInAnswer {
  if (!isObject(value)) {
    return false;
  }
  const { user, device } = value;
  return isPerson(user) && isObject(device) && isId(device.id) && typeof device.name === 'string';
}

export function isCall(value: unknown): value is CallAnswer {
  if (!isObject(value)) {
    return false;
  }
  const { otherUser, secondsLeft } = value;
  return (
    isId(value.id) &&
    isCounter(value.version) &&
    isOneOf(value.type, ['audio', 'video']) &&
    isOneOf(value.role, ['caller', 'recipient']) &&
    isState(value.state) &&
    typeof value.onThisDevice === 'boolean' &&
    isObject(otherUser) &&
    isId(otherUser.id) &&
    typeof otherUser.displayName === 'string' &&
    (secondsLeft === null || isCounter(secondsLeft)) &&
    // Kinds that a newer server adds count as "other": the client shows no reason for them.
    (value.failure === null || typeof value.failure === 'string') &&
    (value.endReason === null || typeof value.endReason === 'string')
  );
}

const isPastCall = (value: unknown): value is PastCallAnswer => {
  if (!isObject(value)) {
    return false;
  }
  const { otherUser } = value;
  return (
    isId(value.id) &&
    isOneOf(value.type, ['audio', 'video']) &&
    isOneOf(value.role, ['caller', 'recipient']) &&
    isState(value.state) &&
    typeof value.missed === 'boolean' &&
    typeof value.new === 'boolean' &&
    typeof value.startedAt === 'string' &&
    typeof value.canCall === 'boolean' &&
    // `null`: the person has been removed.
    (otherUser === null ||
      (isObject(otherUser) && isId(otherUser.id) && typeof otherUser.displayName === 'string'))
  );
};

export const isHistory = (value: unknown): value is HistoryAnswer =>
  isObject(value) &&
  isCounter(value.revision) &&
  typeof value.more === 'boolean' &&
  isCounter(value.newMissed) &&
  Array.isArray(value.calls) &&
  value.calls.every(isPastCall);

export function isSituation(value: unknown): value is SituationAnswer {
  return (
    isObject(value) &&
    isCounter(value.revision) &&
    isCounter(value.settingsVersion) &&
    (value.current === null || isCall(value.current))
  );
}

export function isAction(value: unknown): value is ActionAnswer {
  return isSituation(value) && isObject(value) && (value.call === null || isCall(value.call));
}

export function isSettings(value: unknown): value is SettingsAnswer {
  return (
    isObject(value) &&
    isCounter(value.version) &&
    isObject(value.settings) &&
    Object.values(value.settings).every((item) => typeof item === 'string')
  );
}
