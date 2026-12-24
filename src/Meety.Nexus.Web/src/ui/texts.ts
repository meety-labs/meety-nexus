import { ApiError, type Call, type MessageTone, type PastCall, type RingTone } from '../app';

/** Where the other person of a direct conversation was deleted. */
export const removedText = 'This account was removed.';

const problems: Record<string, string> = {
  'urn:meety-nexus:history-changed': 'There is a newer call. Look at it first.',
  'urn:meety-nexus:code-not-valid': 'This code is not valid. Ask for a new one.',
  'urn:meety-nexus:invalid-name': 'Choose another name for the device.',
  'urn:meety-nexus:login-name-taken': 'This login name is taken. Choose another one.',
  'urn:meety-nexus:too-many-requests': 'Too many attempts. Wait a minute.',
  'urn:meety-nexus:device-not-found': 'This device is no longer in the list.',
  'urn:meety-nexus:invalid-email': 'This is no e-mail address.',
  'urn:meety-nexus:email-taken': 'Another user has this address.',
  'urn:meety-nexus:invalid-picture': 'Choose another picture.',
  'urn:meety-nexus:picture-not-found': 'Gravatar has no picture for your address.',
  'urn:meety-nexus:no-free-meeting': 'No free meeting. Try again later.',
  'urn:meety-nexus:meeting-full': 'The meeting is full.',
  'urn:meety-nexus:invalid-meeting': 'At most 12 hours, 90 days ahead and 10 addresses.',
  'urn:meety-nexus:email-required': 'Confirm your e-mail address first.',
  'urn:meety-nexus:switched-off': 'This server does not offer that.',
  'urn:meety-nexus:user-not-found': 'This person is no longer here.',
  'urn:meety-nexus:conversation-not-found': 'This conversation is gone.',
  'urn:meety-nexus:invalid-conversation': 'Check the name and the people.',
  'urn:meety-nexus:invalid-message': 'Write 1 to 4000 characters.',
  'urn:meety-nexus:message-not-found': 'This message is gone.',
  'urn:meety-nexus:owners-only': 'Only owners can do that.',
  'urn:meety-nexus:direct-conversation': 'Not in a conversation of two.',
  'urn:meety-nexus:person-removed': removedText,
  'urn:meety-nexus:too-many-members': 'Too many people.',
  'urn:meety-nexus:not-the-author': 'Only its author can change it.',
  'urn:meety-nexus:edit-conflict': 'Changed meanwhile. Check, then save again.',
  'urn:meety-nexus:client-too-old': 'Update Nexus.',
  'urn:meety-nexus:invalid-attachment': 'Choose another file.',
  'urn:meety-nexus:attachment-not-found': 'This file is gone.',
  'urn:meety-nexus:attachment-lost': 'This file is lost.',
  'urn:meety-nexus:attachment-refused': 'Not accepted here.',
  'urn:meety-nexus:too-many-attachments': 'Too many files.',
  'urn:meety-nexus:file-too-large': 'Too large.',
  'urn:meety-nexus:quota-exceeded': 'No room left for your files.',
  'urn:meety-nexus:storage-full': 'The server is full.',
  'urn:meety-nexus:files-unavailable': 'Files are unavailable now.',
  unreachable: 'Nexus cannot be reached. Try again.',
};

export const problemText = (error: unknown) =>
  (error instanceof ApiError && problems[error.type]) || 'Nexus cannot be reached. Try again.';

/** For a refusal that is kept by its problem type. */
export const refusalText = (type: string) => problems[type] ?? 'Nexus refused it.';

export const typeText = (call: Call) => (call.type === 'video' ? 'Video call' : 'Audio call');

/** Whoever did not answer calls back. The type stays the same. */
export const againText = (call: Pick<Call, 'role' | 'state'>) =>
  call.role === 'recipient' && !['ended', 'failed'].includes(call.state)
    ? 'Call back'
    : 'Call again';

/** What is going on, or how it ended, for the person who looks at it. */
export function stateText(call: Call) {
  const name = call.otherUser.displayName;
  switch (call.state) {
    case 'connecting':
      return call.role === 'caller' ? 'Connecting…' : 'Incoming call';
    case 'notified':
      return call.role === 'caller' ? 'Notified…' : 'Incoming call';
    case 'ringing':
      return call.role === 'caller' ? 'Ringing…' : 'Incoming call';
    case 'provisioning':
      return call.onThisDevice ? 'Preparing the meeting…' : 'On another device';
    case 'ready':
      return call.onThisDevice ? 'The meeting is ready' : 'On another device';
    case 'busy':
      return call.role === 'caller' ? `${name} is in a call` : 'Missed call';
    case 'unavailable':
      return call.role === 'caller' ? `${name} cannot be reached` : 'Missed call';
    case 'missed':
      return call.role === 'caller' ? 'No answer' : 'Missed call';
    case 'declined':
      return 'Declined';
    case 'cancelled':
      return 'Cancelled';
    case 'failed':
      return call.failure === 'noFreeMeeting'
        ? 'No free meeting. Try again later.'
        : 'The meeting could not be created';
    case 'ended':
      return call.endReason === 'absent'
        ? 'Call ended: one of you was away'
        : call.endReason === 'timeLimit'
          ? 'Call ended: time is up'
          : 'Call ended';
    default:
      return 'Waiting…'; // A state of a newer server.
  }
}

/** One line in the history, without the name. */
export function outcomeText(call: PastCall) {
  const mine = call.role === 'caller';
  switch (call.state) {
    case 'busy':
      return mine ? 'Busy' : 'Missed';
    case 'unavailable':
      return mine ? 'Not reached' : 'Missed';
    case 'missed':
      return mine ? 'No answer' : 'Missed';
    case 'declined':
      return mine ? 'Declined' : 'You declined';
    case 'cancelled':
      return call.missed ? 'Missed' : 'Cancelled';
    case 'failed':
      return 'Failed';
    default:
      return mine ? 'Outgoing' : 'Incoming';
  }
}

export const timeText = (time: string) =>
  new Date(time).toLocaleString(undefined, { dateStyle: 'short', timeStyle: 'short' });

const dayOf = (date: Date) =>
  new Date(date.getFullYear(), date.getMonth(), date.getDate()).getTime();

/** For calls: short for today and yesterday. */
export function whenText(time: string, now = new Date()) {
  const date = new Date(time);
  const clock = date.toLocaleTimeString(undefined, { timeStyle: 'short' });
  const days = Math.round((dayOf(now) - dayOf(date)) / 86_400_000);
  if (days === 0) {
    return clock;
  }
  if (days === 1) {
    return `Yesterday, ${clock}`;
  }
  const sameYear = date.getFullYear() === now.getFullYear();
  const day = date.toLocaleDateString(undefined, {
    day: 'numeric',
    month: 'short',
    ...(sameYear ? {} : { year: 'numeric' }),
  });
  return `${day}, ${clock}`;
}

export const messageToneNames: Record<MessageTone, string> = {
  pop: 'Pop',
  ding: 'Ding',
  knock: 'Knock',
};

export const toneNames: Record<RingTone, string> = {
  classic: 'Classic',
  chime: 'Chime',
  soft: 'Soft',
};

/** The name, or the other people: "Bob, Carol +2". */
/** The title of a conversation on the screen, named as in the list: up to three others. */
export function chatTitle(
  details: {
    name?: string | null;
    members: readonly { user: { id: string; displayName: string } }[];
  },
  me: string,
) {
  const others = details.members.filter(({ user }) => user.id !== me).map(({ user }) => user);
  return conversationTitle(details.name ?? null, others.slice(0, 3), details.members.length);
}

export function conversationTitle(
  name: string | null,
  others: readonly { displayName: string }[],
  /** All members, also the own user. */
  members: number,
) {
  if (name) {
    return name;
  }
  if (others.length === 0) {
    return 'Only you';
  }
  const rest = members - 1 - others.length;
  return others.map(({ displayName }) => displayName).join(', ') + (rest > 0 ? ` +${rest}` : '');
}

/** The time of day only, as in a list of messages. */
export const clockText = (time: string) =>
  new Date(time).toLocaleTimeString(undefined, { timeStyle: 'short' });

/** For the divider between days: Today, Yesterday, or the date. */
export function dayText(time: string, now = new Date()) {
  const date = new Date(time);
  const days = Math.round((dayOf(now) - dayOf(date)) / 86_400_000);
  if (days === 0) return 'Today';
  if (days === 1) return 'Yesterday';
  return date.toLocaleDateString(undefined, {
    weekday: 'long',
    day: 'numeric',
    month: 'long',
    ...(date.getFullYear() === now.getFullYear() ? {} : { year: 'numeric' }),
  });
}

/** The same day, for the dividers. */
export const sameDay = (a: string, b: string) => dayOf(new Date(a)) === dayOf(new Date(b));

/** "Bob is typing…", "Bob and Carol are typing…", "Several people are typing…". */
export function typingText(names: readonly string[]) {
  const [first, second] = names;
  if (!first) return '';
  if (names.length === 1) return `${first} is typing…`;
  if (names.length === 2 && second) return `${first} and ${second} are typing…`;
  return 'Several people are typing…';
}

export const repliesText = (count: number) => (count === 1 ? '1 reply' : `${count} replies`);

/** For a reaction: the emoji and who put it there, such as "👍 You, Ann and 3 more". */
export function reactionText(emoji: string, names: readonly string[], count: number) {
  const more = count - names.length;
  const shown = more > 0 ? [...names, `${more} more`] : [...names];
  const last = shown.pop();
  const who = shown.length > 0 ? `${shown.join(', ')} and ${last}` : (last ?? '');
  return `${emoji} ${who}`;
}

const units = ['KB', 'MB', 'GB'];

/** As people read sizes of files: 820 bytes, 12 KB, 3.4 MB. */
export function sizeText(bytes: number) {
  if (bytes < 1000) return `${bytes} bytes`;
  let size = bytes / 1000;
  let unit = 0;
  while (size >= 1000 && unit < units.length - 1) {
    size /= 1000;
    unit++;
  }
  return `${size < 10 ? size.toFixed(1).replace(/\.0$/, '') : Math.round(size)} ${units[unit]}`;
}

/** What the list of conversations shows of a message without text. */
export const filesText = (names: readonly string[]) =>
  names.length === 1 ? `📎 ${names[0]}` : `📎 ${names.length} files`;
