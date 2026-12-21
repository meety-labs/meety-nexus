// Written by scripts/api-types.mjs from doc/api/client-openapi-v1.json. Do not change it by hand.

export interface AccountAnswer {
  /** As others see the own user, with the present name and picture. */
  user: Person;
  /** The confirmed e-mail address; `null` if there is none. Nobody else sees it. */
  email: null | string;
  /** The address that a code was sent to; `null` if none is waiting. */
  emailToConfirm: null | string;
  /** Whether people who saved each other may see this user connected. */
  showsPresence: boolean;
  /** What this server offers. */
  features: FeaturesAnswer;
}

export interface ActionAnswer {
  /** As in SituationAnswer. */
  revision: number;
  /** As in SituationAnswer. */
  settingsVersion: number;
  /** As in SituationAnswer. */
  current: null | CallAnswer;
  /** The call the request was about, also if it is over. */
  call: null | CallAnswer;
}

export interface CallAnswer {
  /** Of the call, not of the meeting. */
  id: string;
  /** Grows with every state. Data with a lower version is out of date. */
  version: number;
  /** Audio or video. */
  type: CallType;
  /** Of the own user. */
  role: CallRole;
  /** See the rules of calls. */
  state: CallState;
  /** The other person. */
  otherUser: OtherUser;
  /** Whole seconds until this state ends by itself; `null` once the call is over. */
  secondsLeft: null | number;
  /** This device started or accepted the call. Only such a device can join. */
  onThisDevice: boolean;
  /** Why the call has the state `failed`. */
  failure: null | CallFailure;
  /** Why the call has the state `ended`: what a client does with a conversation that goes on. `null` in every other state, and for calls from before version 0.4.0. */
  endReason: null | CallEndReason;
}

export type CallEndReason = 'hungUp' | 'meetingOver' | 'timeLimit' | 'other';

export type CallFailure = 'noFreeMeeting' | 'unavailable';

export type CallRole = 'caller' | 'recipient';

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

export type CallType = 'audio' | 'video';

/** Only what is named changes. */
export interface ChangeAccountRequest {
  /** Whether people who saved each other may see this user connected. */
  showsPresence?: null | boolean;
}

export interface ConfirmEmailRequest {
  /** From the mail. */
  code: string;
}

export interface ContactAnswer {
  /** To call the person. */
  id: string;
  /** Unique. */
  loginName: string;
  /** For people to read. */
  displayName: string;
  /** The version of the picture; `null` if there is none. */
  picture: null | string;
  /** The person has not been disabled. */
  canCall: boolean;
}

export interface CreateAccountRequest {
  /** Of the invitation. It works once. */
  code: string;
  /** Unique, in any case. */
  loginName: string;
  /** What others see. Missing: the login name. */
  displayName: string;
  /** For the list of devices. */
  deviceName: string;
  /** As when signing in: only for programs. */
  token?: null | string;
}

export interface DeviceAnswer {
  id: string;
  name: string;
}

export interface DevicesAnswer {
  /** The newest first. */
  devices: OwnDeviceAnswer[];
}

export interface DirectoryAnswer {
  /** By name. */
  users: ContactAnswer[];
}

export interface EmailRequest {
  /** Where the code is sent. */
  address: string;
}

export interface EnrolRequest {
  /** From the operator, another device of the user, or a mail. */
  code: string;
  /** For the list of devices. */
  deviceName: string;
  /** Only for programs: a token that the program has made itself, 32 random bytes as base64url without padding. If the answer is lost, the same request again gives the same device. Without it, the server makes one. */
  token?: null | string;
}

/** What this server offers. A client hides the rest. */
export interface FeaturesAnswer {
  /** Users can give an e-mail address. */
  email: boolean;
  /** The picture can be taken over from gravatar.com. */
  gravatar: boolean;
  /** People who saved each other see whether the other one is connected. */
  presence: boolean;
  /** Users can create meetings without a call, now or for later. */
  meetings: boolean;
  /** Users can mail the link of a meeting to others, not only to themselves. */
  invitations: boolean;
}

export interface HistoryAnswer {
  /** As in SituationAnswer. Name it when the user has seen or clears this history. */
  revision: number;
  /** At most 50, newest first. */
  calls: PastCallAnswer[];
  /** There are older ones. Ask again with the ID of the last call as `before`. */
  more: boolean;
  /** How many missed calls are new, also if they are not among these. */
  newMissed: number;
}

export interface InvitationAnswer {
  /** Until then the account can be made. */
  expiresAt: string;
  /** The account gets this address, where the invitation was sent; `null` if there is none. */
  email: null | string;
}

export interface InvitationRequest {
  /** From the invitation link, or as it was typed. */
  code: string;
}

export interface JoinAnswer {
  /** The link to the meeting. Whoever has it can enter the meeting, so it is kept only in memory. */
  url: string;
}

export type JsonElement = unknown;

/** For clients that show the conversation themselves, with one of LiveKit's SDKs. */
export interface MediaCredentialsAnswer {
  /** Where the SDK connects to. */
  serverUrl: string;
  /** Whoever has it can enter the meeting as this user, so it is kept only in memory. */
  accessToken: string;
  /** The time to enter. A connection that exists goes on after it. */
  expiresInSeconds: number;
}

export interface MeetingAnswer {
  /** Whoever has it can enter. It is shown only in this answer and in the mails. */
  url: string;
  /** Of a planned meeting. */
  startsAt?: null | string;
  /** Of a planned meeting. */
  endsAt?: null | string;
  /** The addresses that a mail goes to. */
  mailedTo?: null | string[];
}

/** All fields can be left out: a meeting now, mailed to nobody. */
export interface MeetingRequest {
  /** Planned start, with the offset in which the mails show the times. Only with EndsAt. */
  startsAt?: null | string;
  /** Planned end: at most 12 hours after the start, and at most 90 days from now. */
  endsAt?: null | string;
  /** Mail the link to the own confirmed address. */
  mailMe?: boolean;
  /** Mail the link to these addresses: if the server allows it (`features.invitations`), at most 10 with the own one. */
  invite?: null | string[];
}

export interface NotificationProviderAnswer {
  /** Stable; it goes into the path to register. */
  id: string;
  /** What the client needs to register, for example `applicationServerKey` for `web-push`. */
  options: Record<string, string>;
  /** This device has a registration. */
  registered: boolean;
}

export interface NotificationsAnswer {
  /** The providers that the operator has switched on; often none. */
  providers: NotificationProviderAnswer[];
}

/** It has no revision, because it says nothing about the current call. */
export interface OneCallAnswer {
  call: CallAnswer;
}

export interface OtherUser {
  /** To call the person. */
  id: string;
  /** For people to read. */
  displayName: string;
  /** The version of the picture; `null` if there is none. */
  picture: null | string;
}

export interface OwnCodeAnswer {
  /** Works once. It is shown only in this answer. */
  code: string;
  /** Opens the web client with the code filled in. Browsers do not send the part after # to servers. */
  url: string;
  /** Whole seconds until the code expires. */
  secondsLeft: number;
}

export interface OwnDeviceAnswer {
  /** Of the device. */
  id: string;
  /** Chosen by the user. */
  name: string;
  /** When it signed in. */
  enrolledAt: string;
  /** Can be up to an hour older than the truth. */
  lastContactAt: string;
  /** It listens now and can be called. */
  connected: boolean;
  /** It is the device that asks. */
  current: boolean;
}

/** A call that is over. It does not change any more. */
export interface PastCallAnswer {
  /** Of the call. */
  id: string;
  /** Audio or video. */
  type: CallType;
  /** Of the own user. */
  role: CallRole;
  /** How it ended. */
  state: CallState;
  /** The own user was called and did not get to answer. */
  missed: boolean;
  /** Missed, and no device has said yet that the user has seen it. */
  new: boolean;
  /** When the caller called. */
  startedAt: string;
  /** The other person, or `null` if this user has been removed. */
  otherUser: null | OtherUser;
  /** The other person can be called with `POST /calls`. Not so if removed or disabled. */
  canCall: boolean;
  /** Why the call has the state `failed`. */
  failure: null | CallFailure;
  /** Why the call has the state `ended`: what a client does with a conversation that goes on. `null` in every other state, and for calls from before version 0.4.0. */
  endReason: null | CallEndReason;
}

/** A user as others may see it. */
export interface Person {
  /** Never changes. */
  id: string;
  /** Unique. */
  loginName: string;
  /** For people to read. */
  displayName: string;
  /** The version of the picture, to fetch it with; `null` if there is none. */
  picture: null | string;
}

export interface PictureAnswer {
  /** The version of the picture, as in other answers. */
  picture: string;
}

export interface PresenceAnswer {
  /** Their IDs, in no order. */
  users: string[];
}

export interface ProblemDetails {
  type?: null | string;
  title?: null | string;
  status?: null | number;
  detail?: null | string;
  instance?: null | string;
}

/** Something else was first. The problem says what is true now, like a success. */
export interface RefusedAnswer {
  /** What was refused. It keeps its meaning; the texts may change. */
  type: string;
  /** For developers. */
  title: string;
  /** 409. */
  status: number;
  /** As in ActionAnswer. */
  revision: number;
  /** As in ActionAnswer. */
  settingsVersion: number;
  /** As in ActionAnswer. */
  current: null | CallAnswer;
  /** As in ActionAnswer. */
  call: null | CallAnswer;
}

export interface RegisterRequest {
  /** In the provider's format; for `web-push` the browser's `PushSubscription` as JSON. */
  registration: JsonElement;
}

export interface RenameDeviceRequest {
  name: string;
}

export interface SeenRequest {
  /** Of the history that the user has before their eyes. */
  revision: number;
}

export interface SettingsAnswer {
  /** Grows with every change. Compare it with `settingsVersion` in the answers about calls. */
  version: number;
  /** Values by key. Ignore keys and values you do not know, and leave them as they are. */
  settings: Record<string, string>;
}

export interface SettingsRequest {
  /** Only what changes: new values by key, `null` to remove a setting. */
  settings: Record<string, null | string>;
}

export interface SignInAnswer {
  /** This device. */
  device: DeviceAnswer;
  /** The account it is signed in to. */
  user: Person;
  /** Only for programs. A browser gets a cookie that its pages cannot read. */
  token?: null | string;
}

export interface SignInByEmailRequest {
  /** Of the user who wants to sign in. */
  address: string;
}

export interface SignInWaysAnswer {
  /** A code to sign in can be sent to the e-mail address of a user. */
  byEmail: boolean;
}

export interface SituationAnswer {
  /** Grows with every change to the calls or settings of this user, also when the history is cleared. */
  revision: number;
  /** If it is not the version of the settings you know, fetch them. */
  settingsVersion: number;
  /** The call that is not over, if there is one. */
  current: null | CallAnswer;
}

export interface StartRequest {
  /** Chosen by the client; the same when it repeats the request. */
  requestId: string;
  /** Who is called. */
  userId: string;
  /** What the caller has in mind: audio or video. */
  type: CallType;
  /** A forgotten call that shall end first, after asking the user. */
  endCall?: null | string;
}

export interface UsersAnswer {
  users: Person[];
}
