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
  /** Whether the server removes the location from photos that the own user sends (JPEG, PNG and WebP; other files are sent as they are). New accounts get the default of the installation. */
  removesPhotoLocation: boolean;
  /** Whether devices with notifications switched on are woken for new messages from others, not only for calls. On for new accounts. */
  notifiesMessages: boolean;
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

export interface AddMembersRequest {
  /** To add. Who is a member already stays as they are. */
  users: string[];
}

export interface AttachmentItem {
  /** Stays the same. */
  id: string;
  /** As uploaded, cleaned: no folders, no control characters, at most 255 characters. */
  name: string;
  /** What the server found or the client declared; `application/octet-stream` if unknown. Pictures are only of the types that browsers show safely. */
  contentType: string;
  /** In bytes. */
  size: number;
  /** Of a picture, in pixels, if known. */
  width: null | number;
  /** Of a picture, in pixels, if known. */
  height: null | number;
  /** `false` once the file was lost: show that something was there, without a link. */
  available: boolean;
  /** `true` if the browser shows it with `inline=true`: pictures, and sound and video of types that browsers play. Others only come as a download. */
  inline: boolean;
  /** Only in the answer to an upload: `true` if it is a photo whose location was removed, or that had none; `false` if it was kept, because the own setting is off or the file is no JPEG, PNG or WebP that the server can read. */
  locationRemoved?: null | boolean;
}

export interface AttachmentsAnswer {
  /** The largest file. */
  maxFileBytes: number;
  /** Files in one message. */
  maxPerMessage: number;
  /** All files of a user together, sent or not. */
  quotaBytes: number;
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

export type CallEndReason = 'hungUp' | 'meetingOver' | 'timeLimit' | 'absent' | 'other';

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
  /** Whether the server removes the location from photos that the own user sends from now on. */
  removesPhotoLocation?: null | boolean;
  /** Whether devices with notifications switched on are woken for new messages from others. */
  notifiesMessages?: null | boolean;
}

export interface ChangeConversationRequest {
  /** New name, or `""` to remove it. Left out: unchanged. */
  name?: null | string;
  /** For later members. Left out: unchanged. */
  history?: null | HistoryRule;
}

export interface ChangeMemberRequest {
  /** `owner` or `member`. */
  role: MemberRole;
}

export interface ChangesAnswer {
  /** In the order of the changes: messages of the conversation and replies (with `threadId`), deleted ones as deleted. Replace what is known by ID. */
  messages: MessageItem[];
  /** Ask from here next time. */
  position: string;
  /** Ask again from `position` now. */
  hasMore: boolean;
  /** The view is another one, for example after clearing on another device: drop the messages of the conversation and read the newest page again. `messages` is empty then. */
  reset: boolean;
  /** Messages up to this sequence are not visible to the own user. */
  visibleAfter: number;
}

export interface ClearRequest {
  /** The sequence of the newest message that the user has seen: newer ones stay. */
  upTo: number;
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

export interface ConversationAnswer {
  /** Stays the same. */
  id: string;
  /** `direct` or `group`. */
  kind: ConversationKind;
  /** Of a group; `null` if it has none. */
  name: null | string;
  /** What new members of a group can read: `joined` (what is written after they join) or `all`. */
  history: HistoryRule;
  /** Of the own user. */
  role: MemberRole;
  /** The earliest first, with the own user. */
  members: MemberItem[];
  /** The own user sees the messages after this sequence. */
  visibleAfter: number;
  /** The sequence up to which the own user has read. */
  readUpTo: number;
  /** Of the newest message; 0 before the first. */
  lastSequence: number;
  /** Grows with every change. */
  version: number;
  /** When it was created. */
  createdAt: string;
}

export interface ConversationItem {
  /** Stays the same. */
  id: string;
  /** `direct` (two users, always the same) or `group`. Clients show other kinds that they do not know as not supported. */
  kind: ConversationKind;
  /** Of a group; `null` if it has none. Then the others name it. */
  name: null | string;
  /** Up to three other members, the earliest first. */
  others: Person[];
  /** How many, with the own user. */
  members: number;
  /** Of the own user. */
  role: MemberRole;
  /** The newest message that the own user can see; `null` if there is none. */
  last: null | MessageItem;
  /** Messages of others after `readUpTo`, not deleted; at most 99. */
  unread: number;
  /** The sequence up to which the own user has read, on any device. */
  readUpTo: number;
  /** Grows with every change in the conversation. */
  version: number;
  /** Of the newest message, or of the creation. */
  activeAt: string;
}

export type ConversationKind = 'direct' | 'group';

/** New messages from others in one conversation, as a woken device may show them: never text, file names or the name of a group. */
export interface ConversationNews {
  /** The conversation. */
  id: string;
  /** Whether it is a direct conversation or a group. */
  kind: ConversationKind;
  /** The display name of whoever wrote the newest of them. */
  sender: string;
  /** How many, at most 99. */
  count: number;
}

export interface ConversationsAnswer {
  /** The most recently active first. */
  conversations: ConversationItem[];
  /** Pass it as `after` for the next page; `null` on the last one. */
  next: null | string;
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

export interface CreateConversationRequest {
  /** `direct` or `group`. */
  kind: ConversationKind;
  /** For `direct`: the other user. Their conversation is opened if it exists. */
  with?: null | string;
  /** For `group`: optional, 1 to 64 characters. */
  name?: null | string;
  /** For `group`: the other users; the own user becomes owner. At most 100 with it, unless the operator chose another limit. */
  members?: null | string[];
  /** For `group`: `joined` (the default) or `all`. */
  history?: null | HistoryRule;
}

export type Departure = 'close' | 'return' | 'closeOrReturn';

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

export interface EditRequest {
  /** Plain text, 1 to 4000 characters after trimming; may be empty while the message has files. */
  text: string;
  /** The `contentRevision` of the message that the edit began from. Required; if the message has changed since, the edit is refused with `edit-conflict` and the message as it is now. */
  expectedContentRevision: number;
  /** All files of the message afterwards: those left out go, new IDs are own uploads in this conversation that were not sent yet. Omit it to keep the files. */
  attachments?: null | string[];
}

export interface ElsewhereAnswer {
  /** A personal link for another browser, to show as text and QR code. Whoever has it can join as the user while it is valid; keep it only in memory, and hide it when it expires. */
  url: string;
  /** The time to enter with it. */
  expiresInSeconds: number;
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
  /** Users have conversations with messages. Missing from servers before they existed. */
  messages: boolean;
  /** What users may send as files in messages; `null` if they cannot. */
  attachments: null | AttachmentsAnswer;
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

/** What new members of a group can read. */
export type HistoryRule = 'joined' | 'all';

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
  /** The user is in this call on another device already: the link enters with camera, microphone and sound off. Say so. */
  alsoElsewhere?: boolean;
  /** How long the link can be used to enter from now. A client that keeps it asks for a new one before then; a meeting entered stays. */
  expiresInSeconds?: number;
}

export interface JoinRequest {
  /** What Meety's page does when the person leaves: `close` (default; a window of the client's
    own), `return` to the web client (an installed web app), or `closeOrReturn` (a browser tab). */
  onLeave?: null | Departure;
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

export interface MemberItem {
  /** Who. */
  user: Person;
  /** `owner` or `member`. */
  role: MemberRole;
  /** Of this membership. */
  joinedAt: string;
}

export type MemberRole = 'member' | 'owner';

export interface MessageItem {
  /** Stays the same. */
  id: string;
  /** Its place in the conversation: 1, 2, 3 and so on. A page is in this order. */
  sequence: number;
  /** `null` once the author's account was deleted. */
  author: null | Person;
  /** `text`. Clients show other kinds that they do not know as not supported, so later kinds do not break them. */
  kind: MessageKind;
  /** Plain text, never markup; `null` once deleted. Empty if the message has only files. */
  text: null | string;
  /** When it was written. */
  createdAt: string;
  /** Of the last edit. */
  editedAt: null | string;
  /** The message keeps its place without its text. */
  deletedAt: null | string;
  /** The version of the conversation in which it last changed. */
  changedIn: number;
  /** For a reply: the message whose thread it is in. Threads have one level. */
  threadId: null | string;
  /** For a message of the conversation: how many replies its thread has, deleted ones not counted. */
  replies: number;
  /** When the newest reply that is not deleted was written. */
  lastReplyAt: null | string;
  /** Each emoji once, in the order in which it was first put on the message. Empty once deleted. */
  reactions: ReactionItem[];
  /** Files, in the order of their upload. Empty once deleted. */
  attachments: AttachmentItem[];
  /** Grows only with the text and the files, and on deletion. An edit names the one it began from. */
  contentRevision: number;
}

export type MessageKind = 'text';

export interface MessagesAnswer {
  /** Oldest first; messages of the conversation, without replies. */
  messages: MessageItem[];
  /** `false` if there are older messages: ask with `before` the oldest sequence. */
  complete: boolean;
  /** Where the changes after this page begin, for `changes?after=`. Keep it as it is. */
  position: string;
}

export interface NewsAnswer {
  /** The newest first, at most 20. Empty if nothing has come since the device was last connected. */
  conversations: ConversationNews[];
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
  /** `true` for a deleted account: the name is then `Removed user`, the login name empty, and it can be neither found nor reached. */
  removed?: boolean;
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

export interface ReactionItem {
  /** One emoji, with its modifiers. */
  emoji: string;
  /** How many members put it there. */
  count: number;
  /** Whether the own user did. */
  mine: boolean;
  /** The IDs of the first of them, at most 10, in the order in which they reacted. */
  users: string[];
}

export interface ReactRequest {
  /** One emoji, with its modifiers, such as a skin tone. */
  emoji: string;
  /** `true` to put it on the message, `false` to take it away. */
  on: boolean;
}

export interface ReadRequest {
  /** The sequence of the newest message that the user has seen. */
  upTo: number;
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

export interface RepliesAnswer {
  /** The message of the thread as it is now, with its count of replies. It is in no page. */
  root: MessageItem;
  /** Oldest first. */
  messages: MessageItem[];
  /** `false` if there are older replies: ask with `before` the oldest sequence. */
  complete: boolean;
  /** Where the changes after this page begin, for `changes?after=`. */
  position: string;
}

export interface SeenRequest {
  /** Of the history that the user has before their eyes. */
  revision: number;
}

export interface SendRequest {
  /** Chosen by the client; the same when it repeats the request. */
  requestId: string;
  /** Plain text, 1 to 4000 characters after trimming; with files it may be empty or left out. */
  text?: null | string;
  /** To reply in the thread of this message of the conversation. Omit it for the conversation itself. */
  threadId?: null | string;
  /** IDs of own uploads in this conversation that were not sent yet. */
  attachments?: null | string[];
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

export type Stream = string;

export interface TypingRequest {
  /** Typing in the thread of this message; omit it for the conversation itself. */
  threadId?: null | string;
}

export interface UsersAnswer {
  users: Person[];
}
