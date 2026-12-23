// Written by scripts/api-types.mjs from doc/api/admin-openapi-v1.json. Do not change it by hand.

export interface AccountStatus {
  /** That are active. */
  users: number;
  /** That cannot sign in. */
  disabledUsers: number;
  /** That are signed in. */
  devices: number;
  /** With an open event stream. It does not say that somebody looks at them. */
  connectedDevices: number;
  /** Deleted accounts, kept without anything personal so that their messages keep an author. */
  removedUsers: number;
}

export interface AdminSignInRequest {
  name: string;
  password: string;
}

/** Where the bytes of an attachment are in their life. Stored as words. */
export type AttachmentState = 'uploading' | 'ready' | 'deleting' | 'lost';

/** What was done. Stored and shown as words, so existing names stay as they are. */
export type AuditAction =
  | 'signIn'
  | 'confirm'
  | 'setup'
  | 'changePassword'
  | 'createAdministrator'
  | 'resetAdministrator'
  | 'removeAdministrator'
  | 'createUser'
  | 'changeUser'
  | 'disableUser'
  | 'enableUser'
  | 'deleteUser'
  | 'createCode'
  | 'withdrawCode'
  | 'removeDevice'
  | 'removeAllDevices'
  | 'revokeAll'
  | 'cleanup'
  | 'renewKeys'
  | 'changeEmail'
  | 'removePicture'
  | 'createInvitation'
  | 'withdrawInvitation'
  | 'register'
  | 'verifyFiles'
  | 'sweepFiles'
  | 'jobDone'
  | 'jobFailed'
  | 'restoreFiles'
  | 'emptyQuarantine'
  | 'changeSettings';

export interface AuditAnswer {
  /** The newest first. */
  records: AuditEntry[];
  /** There are older ones. Ask again with the last ID as `before`. */
  more: boolean;
}

/** One audit record with the names of today. The record itself has only IDs. */
export interface AuditEntry {
  /** Grows with time. */
  id: number;
  /** When. */
  at: string;
  /** What. */
  action: AuditAction;
  /** `false`: an attempt that was refused. */
  succeeded: boolean;
  /** On the command line of the server. */
  local: boolean;
  /** Who; `null` for the command line and for strangers. */
  administratorId: null | string;
  /** `null` if there is no such administrator any more. */
  administratorName: null | string;
  /** Whom it is about. */
  userId: null | string;
  /** The login name; `null` if the user was deleted. */
  userName: null | string;
  /** The device, administrator or call that it is about. */
  subjectId: null | string;
  /** `null` if it does not exist any more. */
  subjectName: null | string;
  /** How many, for actions about many. */
  count: null | number;
}

export type CallState =
  | 'connecting'
  | 'notified'
  | 'ringing'
  | 'provisioning'
  | 'ready'
  | 'busy'
  | 'unavailable'
  | 'missed'
  | 'declined'
  | 'cancelled'
  | 'failed'
  | 'ended';

export interface CallStatus {
  /** That are not over, the oldest first, at most 100. */
  current: CurrentCall[];
  /** How many there are. */
  currentCount: number;
  /** Outcomes of the last 24 hours. */
  lastDay: OutcomeCount[];
  /** Outcomes of the last 7 days. */
  lastWeek: OutcomeCount[];
}

export type CallType = 'audio' | 'video';

/** Only what is named changes. */
export interface ChangeUserRequest {
  /** Unique, in any case. */
  loginName?: null | string;
  /** What others see. */
  displayName?: null | string;
  /** Disabling signs out all devices and ends the present call. Enabling brings no device back. */
  disabled?: null | boolean;
  /** E-mail address, or an empty text to remove it. It counts as confirmed, and the address from before gets a mail. Needs a confirmation. */
  email?: null | string;
}

export interface CodeAnswer {
  /** Shown only in this answer. */
  code: string;
  /** Opens the communication client with the code filled in. Browsers do not send the part after # to servers. */
  url: string;
  /** Afterwards a new code is needed. */
  expiresAt: string;
}

export interface ConversationStatus {
  /** All groups. */
  groups: number;
  /** All conversations between two people. */
  direct: number;
  /** Groups with members but no owner: left behind by deleted accounts before 0.4.9. Nobody can add members, rename them or make somebody owner. */
  groupsWithoutOwner: number;
  /** Conversations that nobody can read any more, with their messages and files: left behind when the accounts of all members were deleted before 0.4.9. Nothing removes them on its own. */
  withoutMembers: number;
}

export interface CreateInvitationRequest {
  /** Between 15 minutes and 30 days from now. Missing: the default validity. */
  expiresAt?: null | string;
  /** Sends the invitation there, with the link and a QR code. The new account gets this address. An open invitation to the same address stops working. */
  email?: null | string;
  /** Whom it is for, 1 to 64 characters. Only administrators see it. */
  note?: null | string;
}

export interface CreateUserRequest {
  /** Unique, in any case. */
  loginName: string;
  /** What others see. Missing: the login name. */
  displayName?: null | string;
  /** E-mail address. It counts as confirmed, and other users do not see it. */
  email?: null | string;
}

export interface CurrentCall {
  /** The beginning of the ID, as it is in the log. */
  id: string;
  /** Display name. */
  caller: string;
  /** Display name. */
  recipient: string;
  /** Audio or video. */
  type: CallType;
  /** The present one. `ready` means that there is a link, not that anybody is in the meeting. */
  state: CallState;
  /** When the call was started. */
  startedAt: string;
}

export interface DatabaseStatus {
  /** How long a simple question took. */
  answerMilliseconds: number;
  /** Of PostgreSQL. */
  version: string;
  /** Of the database. */
  sizeBytes: number;
  /** That the PostgreSQL server has open, also for others. */
  connections: number;
  /** That it allows. */
  maxConnections: number;
  /** When Nexus asked. */
  checkedAt: string;
}

export interface DeviceInfo {
  /** The device. */
  id: string;
  /** Chosen by the user. */
  name: string;
  /** When it signed in. */
  enrolledAt: string;
  /** Can be up to an hour older than the truth. */
  lastContactAt: string;
  /** It listens now and can be called. */
  connected: boolean;
}

export interface EmptiedAnswer {
  /** Objects deleted. */
  deleted: number;
}

export interface FileSettings {
  /** The largest file. */
  maxFileBytes: number;
  /** All files of one user. */
  quotaPerUserBytes: number;
  /** An object without a record is set aside when it is older. */
  graceHours: number;
  /** What is set aside is deleted after so many days. */
  quarantineDays: number;
  /** Every file is checked within so many days. */
  verifyDays: number;
}

export interface FileStateCount {
  /** Where the files are in their life. */
  state: AttachmentState;
  /** How many. */
  count: number;
  /** Together. */
  bytes: number;
}

export interface FileStatus {
  /** Files in messages are switched on. */
  enabled: boolean;
  /** The store can be used: files can be uploaded and downloaded, and the checks run. */
  available: boolean;
  /** Why the store cannot be used. */
  problem: null | string;
  /** Of the store, if it can tell. */
  space: null | StoreSpace;
  /** Files by state; the bytes of uploads are those announced. */
  states: FileStateCount[];
  /** Ready and lost files not checked within `VerifyDays`: they are next. */
  unchecked: number;
  /** The file checked longest ago was checked then; `null` if none was. */
  oldestCheckAt: null | string;
  /** What is set aside; `null` while the store cannot be used. */
  quarantine: null | QuarantineContent;
  /** The last sweep, and whether the sweep waits for an administrator. */
  sweep: SweepRecord;
  /** The 10 users with the most bytes. */
  topUsers: FileUser[];
  /** The settings that apply. */
  settings: FileSettings;
}

export interface FileUser {
  /** Whose files. */
  userId: string;
  /** Of the user. */
  loginName: string;
  /** Of the user. */
  displayName: string;
  /** Ready or uploading: what counts towards the quota. */
  files: number;
  /** Together. */
  bytes: number;
}

export interface InstallationDefaultsInfo {
  /** New accounts begin with the location removed from their photos. Existing accounts keep their own choice. */
  newUsersRemovePhotoLocation: boolean;
}

/** An invitation as administrators see it. The code is not in it: only its hash is kept. */
export interface InvitationInfo {
  /** Never changes. */
  id: string;
  /** What has become of it. */
  state: InvitationState;
  /** When it was made. */
  createdAt: string;
  /** Afterwards it cannot be used. */
  expiresAt: string;
  /** Where it was sent; `null` if it was passed on otherwise. The new account gets this address. */
  email: null | string;
  /** Whom it is for, as the administrator wrote it. The invited person does not see it. */
  note: null | string;
  /** When the account was made. */
  usedAt: null | string;
  /** The account; `null` if there is none (any more). */
  userId: null | string;
  /** Of the account. */
  loginName: null | string;
  /** When it was withdrawn. */
  withdrawnAt: null | string;
}

export interface InvitationsAnswer {
  /** The newest first, at most 200. Used, withdrawn and expired ones stay 30 days. */
  invitations: InvitationInfo[];
  /** How long a new invitation is valid if no end is given. */
  defaultHours: number;
  /** The latest end that can be given, from now. */
  longestHours: number;
  /** Invitations can be sent by mail. */
  mail: boolean;
}

export type InvitationState = 'open' | 'used' | 'expired' | 'withdrawn';

/** Long work of administrators, as it stands. */
export interface JobInfo {
  /** Its address is `/admin/v1/jobs/{id}`. */
  id: string;
  /** What it does. */
  kind: JobKind;
  /** `running` until it is `done` or has `failed`. */
  state: JobState;
  /** Files checked, or objects listed and then moved. */
  processed: number;
  /** When it began. */
  startedAt: string;
  /** When it ended; `null` while it runs. */
  endedAt: null | string;
  /** The outcome of a check of files, once done. */
  verify?: null | VerifyOutcome;
  /** The outcome of a sweep, once done. */
  sweep?: null | SweepOutcome;
}

export type JobKind = 'verifyFiles' | 'sweepFiles';

export type JobState = 'running' | 'done' | 'failed';

export interface LastMailFailure {
  /** When. */
  at: string;
  /** Why. */
  failure: MailFailure;
}

export interface LastMeetingRequest {
  /** When the answer came. */
  at: string;
  /** What became of it. */
  result: MeetingRequestResult;
}

/** Temporary data from before the last start, for example from a backup. */
export interface Leftovers {
  /** The last start of the server. Only what nobody has used since counts. */
  before: string;
  /** That are not over. */
  calls: number;
  /** Those among them with a meeting. People may still be talking there. */
  meetingsReady: number;
  /** Unused one-time codes, also those sent by e-mail, and open invitations. */
  codes: number;
  /** Of other administrators, or other sign-ins of the same one. */
  sessions: number;
  /** Remembered starts of calls. */
  requests: number;
}

/** Why a mail was not delivered, in words that contain nothing of it. */
export type MailFailure =
  'notReachable' | 'notEncrypted' | 'signInRefused' | 'refused' | 'temporaryProblem';

export interface MailStatus {
  /** A mail server is set. */
  on: boolean;
  /** Since the start of Nexus; `null` if there was none. */
  lastSentAt: null | string;
  /** Since the start of Nexus; `null` if there was none. */
  lastFailure: null | LastMailFailure;
}

export type MeetingRequestResult = 'created' | 'noFreeMeeting' | 'unavailable';

export interface MeetyStatus {
  /** It answered Nexus. That says nothing about sound and video. */
  reachable: boolean;
  /** Whether it accepts requests for meetings; `null` if unknown. */
  integrationApi: null | boolean;
  /** Of Meety; `null` if unknown. */
  version: null | string;
  /** If Meety is too old for this Nexus: the first version that is not. Otherwise `null`. */
  updateTo: null | string;
  /** When Nexus asked. */
  checkedAt: string;
  /** Since the start of Nexus; `null` if there was none. */
  lastRequest: null | LastMeetingRequest;
}

export interface NewInvitationAnswer {
  /** As it is listed. */
  invitation: InvitationInfo;
  /** Shown only in this answer. */
  code: string;
  /** Opens the communication client with a form to make an account. Browsers do not send the part after # to servers. */
  url: string;
  /** The link as a QR code: a PNG picture as a `data:` URL. */
  qrCode: string;
}

export interface OutcomeCount {
  /** How the calls ended. */
  outcome: CallState;
  /** How many. */
  count: number;
}

export interface PasswordRequest {
  password: string;
}

export interface ProblemDetails {
  type?: null | string;
  title?: null | string;
  status?: null | number;
  detail?: null | string;
  instance?: null | string;
}

export interface QuarantineContent {
  /** Objects set aside. */
  count: number;
  /** Together. */
  bytes: number;
  /** When the oldest of them was set aside; `null` if there are none. */
  oldestAt: null | string;
}

export interface RemovedAnswer {
  /** How many devices there were. */
  removed: number;
}

export interface RestoredFiles {
  /** Objects put back. */
  restored: number;
  /** Lost files that are ready again. */
  found: number;
}

export interface RevokedSignIns {
  /** How many had something to lose. */
  users: number;
  /** How many were signed out. */
  devices: number;
  /** How many open invitations were withdrawn. */
  invitations: number;
}

export interface ServerStatus {
  /** Of Nexus. */
  version: string;
  /** Of the build; `null` if unknown. */
  commit: null | string;
  /** When the server started. */
  startedAt: string;
  /** Whether it can change the database, so that calls work. */
  ready: boolean;
  /** Of all processors, since the last look. */
  processorPercent: null | number;
  /** In use. */
  memoryBytes: number;
  /** Of the container; `null` if there is none. */
  memoryLimitBytes: null | number;
  /** Event streams, one per open tab or program. */
  openStreams: number;
}

export interface SessionAnswer {
  /** Of the administrator. */
  name: string;
}

export interface SetupRequest {
  /** From the setup link, the part after #. */
  code: string;
  /** 12 to 128 characters. */
  password: string;
}

/** How the installation is doing. A part that cannot be determined is `null`, never zero, and does not hide the others. */
export interface Status {
  /** The process itself. */
  server: ServerStatus;
  /** PostgreSQL. */
  database: null | DatabaseStatus;
  /** Users and devices. */
  accounts: null | AccountStatus;
  /** Present and past ones. */
  calls: null | CallStatus;
  /** As far as Nexus knows. It does not know who is in a meeting. */
  meety: null | MeetyStatus;
  /** The mail server. */
  mail: MailStatus;
  /** How many there are, and how many are in a state that Nexus no longer leaves behind. */
  conversations: null | ConversationStatus;
}

export interface StoreSpace {
  /** What can still be written. */
  freeBytes: number;
  /** Of the volume or service. */
  totalBytes: number;
}

export interface SweepOutcome {
  /** Objects in the store. */
  listed: number;
  /** Objects without a row, older than the grace period. */
  orphans: number;
  /** Of them, set aside. */
  moved: number;
  /** There were too many to set aside without asking: nothing was moved. */
  tripped: boolean;
}

export interface SweepRecord {
  /** The sweep waits for an administrator since then: after a restore, or since the breaker tripped. */
  pausedSince: null | string;
  /** The last sweep that was not a dry run. */
  sweptAt: null | string;
  /** What it found and did. */
  last: null | SweepOutcome;
}

export interface SweepRequest {
  /** Only count. */
  dryRun: boolean;
  /** Set them aside also when there are many. Look at a dry run first. */
  force: boolean;
}

export interface TestMailAnswer {
  /** Why the mail server has not taken it; `null` if it has. */
  failure: null | MailFailure;
}

export interface TestMailRequest {
  /** Who gets it. */
  address: string;
}

export interface UserDevicesAnswer {
  /** The newest first. */
  devices: DeviceInfo[];
}

/** A user as an operator sees them. */
export interface UserInfo {
  /** Never changes. */
  id: string;
  /** Unique. */
  loginName: string;
  /** What others see. */
  displayName: string;
  /** Cannot sign in and cannot be found. */
  disabled: boolean;
  /** When the account was made. */
  createdAt: string;
  /** How many are signed in. */
  devices: number;
  /** How many of them listen now. */
  connected: number;
  /** Of the unused one-time code; `null` if there is none. */
  codeExpiresAt: null | string;
  /** The e-mail address; `null` if there is none. Other users do not see it. */
  email: null | string;
  /** The version of the picture; `null` if there is none. */
  picture: null | string;
}

export interface UsersAnswer {
  /** By login name. */
  users: UserInfo[];
  /** There are more. Ask again with the last login name as `after`. */
  more: boolean;
}

export interface VerifyOutcome {
  /** Files whose bytes were looked for. */
  checked: number;
  /** Of them, ready files whose bytes are missing or of another size. */
  lost: number;
  /** Of them, lost files whose bytes are there again. */
  found: number;
}

export interface VerifyRequest {
  /** Only the lost files, for example after objects were put back. */
  lostOnly: boolean;
}
