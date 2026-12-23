import type { AuditAction, AuditEntry, CallState, MailFailure } from '../api';

export const notAvailable = 'not available';

const day = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' });
const exact = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'medium' });

export const timeText = (iso: string) => day.format(new Date(iso));
export const exactTimeText = (iso: string) => exact.format(new Date(iso));

/** "< 1 min", "3 min", "2 h 5 min", "4 d 3 h" */
export function durationText(from: string, to = Date.now()) {
  const minutes = Math.max(0, Math.floor((to - Date.parse(from)) / 60_000));
  const hours = Math.floor(minutes / 60);
  return hours >= 24
    ? `${Math.floor(hours / 24)} d ${hours % 24} h`
    : hours > 0
      ? `${hours} h ${minutes % 60} min`
      : minutes > 0
        ? `${minutes} min`
        : '< 1 min';
}

export const sizeText = (bytes: number) =>
  bytes >= 1e9
    ? `${(bytes / 1e9).toFixed(1)} GB`
    : bytes >= 1e6
      ? `${Math.round(bytes / 1e6)} MB`
      : bytes >= 1e3
        ? `${Math.round(bytes / 1e3)} KB`
        : `${bytes} bytes`;

export const stateTexts: Record<CallState, string> = {
  connecting: 'Connecting',
  notified: 'Notified',
  ringing: 'Ringing',
  provisioning: 'Preparing the meeting',
  ready: 'Meeting ready',
  busy: 'Busy',
  unavailable: 'Not reachable',
  missed: 'No answer',
  declined: 'Declined',
  cancelled: 'Cancelled',
  failed: 'No meeting',
  ended: 'Ended',
};

export const actionTexts: Record<AuditAction, string> = {
  signIn: 'Sign in',
  confirm: 'Enter password again',
  setup: 'Set first password',
  changePassword: 'Change password',
  createAdministrator: 'Create administrator',
  resetAdministrator: 'Reset administrator',
  removeAdministrator: 'Remove administrator',
  createUser: 'Create user',
  changeUser: 'Rename user',
  disableUser: 'Disable user',
  enableUser: 'Enable user',
  deleteUser: 'Delete user',
  createCode: 'Create code',
  withdrawCode: 'Withdraw code',
  removeDevice: 'Sign out device',
  removeAllDevices: 'Sign out all devices',
  revokeAll: 'Sign out everybody',
  cleanup: 'Clean up',
  renewKeys: 'Renew keys',
  changeEmail: 'Change e-mail',
  removePicture: 'Remove picture',
  createInvitation: 'Create invitation',
  withdrawInvitation: 'Withdraw invitation',
  register: 'Create account by invitation',
  verifyFiles: 'Check files',
  sweepFiles: 'Set aside unknown files',
  jobDone: 'Job done',
  jobFailed: 'Job failed',
  restoreFiles: 'Put back files',
  emptyQuarantine: 'Delete files set aside',
  changeSettings: 'Change defaults',
};

export const mailTexts: Record<MailFailure, string> = {
  notReachable: 'The mail server does not answer.',
  notEncrypted: 'No encrypted connection to the mail server.',
  signInRefused: 'The mail server refuses the user name or password.',
  refused: 'The mail server refuses the mail.',
  temporaryProblem: 'The mail server cannot take it now.',
};

const short = (id: string) => id.slice(0, 8);

export const whoText = (entry: AuditEntry) =>
  entry.action === 'register'
    ? 'Invited person'
    : entry.local
      ? 'Command line'
      : (entry.administratorName ??
        (entry.administratorId ? `Removed (${short(entry.administratorId)})` : 'Unknown'));

/** Whom or what it is about. A name that does not exist any more is not shown. */
export const aboutText = (entry: AuditEntry) =>
  [
    entry.userId && (entry.userName ?? `Deleted user (${short(entry.userId)})`),
    entry.subjectId && (entry.subjectName ?? short(entry.subjectId)),
    entry.count !== null && `${entry.count}`,
  ]
    .filter(Boolean)
    .join(', ');

/** Choices of validity in hours: the usual ones and the default of the server, up to the longest. */
export function validities(defaultHours: number, longestHours: number) {
  return [...new Set([24, 72, 168, 720, defaultHours])]
    .filter((hours) => hours <= longestHours)
    .sort((a, b) => a - b);
}

export const validityText = (hours: number) =>
  hours % 24 === 0
    ? `${hours / 24} ${hours === 24 ? 'day' : 'days'}`
    : `${hours} ${hours === 1 ? 'hour' : 'hours'}`;
