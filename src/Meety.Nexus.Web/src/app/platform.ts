import type { CallType, Departure } from '../protocol';

/** The tones that people can choose. The names are stored in their settings. */
export const ringTones = ['classic', 'chime', 'soft'] as const;
export type RingTone = (typeof ringTones)[number];
/** Short sounds for new messages, played once. */
export const messageTones = ['pop', 'ding', 'knock'] as const;
export type MessageTone = (typeof messageTones)[number];
/** Everything that can be heard. */
export type ToneName = RingTone | MessageTone | 'waiting';

export interface Sound {
  /** Whether there can be sound at all. */
  readonly possible: boolean;
  /** Whether it may be played now. Browsers allow it only after somebody has used the page. */
  readonly ready: boolean;
  onReady(listener: () => void): () => void;
  /** Call this directly in a click. */
  unlock(): Promise<void>;
  /** Plays until `signal` ends it, or once. `waiting` is what a caller hears.
   * @returns whether it has begun. */
  play(tone: ToneName, signal: AbortSignal, once?: boolean): Promise<boolean>;
}

/** What the system shows beside all programs. */
export interface Notifications {
  /** `default` means that the person has not decided yet. */
  readonly permission: 'impossible' | NotificationPermission;
  /** The person has decided, here or in another page. */
  onChange(listener: () => void): () => void;
  /** Call this directly in a click. */
  ask(): Promise<void>;
  /** Shows the call until `signal` ends it. A click on it brings this page to the front.
   * @returns whether it is shown. */
  show(call: ShownCall, signal: AbortSignal): Promise<boolean>;
  /** Shows new messages of one conversation, in place of what it showed for it before. A click brings this page to
   * the front and calls `onOpen`. Missing where the system shows none. */
  showMessages?(messages: ShownMessages, onOpen: () => void): void;
  /** Whether `showMessages` can show something now, where it differs from `permission` being `granted`: on Android a
   * page shows them through the service worker, though it cannot show calls. */
  readonly showsMessages?: boolean;
}

/** Never the text, nor the name of a group. */
export interface ShownMessages {
  conversation: string;
  sender: string;
  count: number;
  group: boolean;
}

export interface ShownCall {
  call: string;
  name: string;
  type: CallType;
  silent: boolean;
}

/** A push service of the browser's maker that wakes Nexus while no page is open. */
export interface Push {
  /** `homeScreen`: only after Nexus has been added to the Home Screen, as on iPhone and iPad.
   * `blocked`: the person has blocked notifications from Nexus. */
  readonly state: 'possible' | 'homeScreen' | 'blocked';
  /** The subscription of this browser, and the key it was made with. */
  current(): Promise<{ subscription: unknown; key: string | null } | null>;
  /** Call this directly in a click: it may ask for permission. Rejects if the person refuses. */
  subscribe(key: string): Promise<unknown>;
  unsubscribe(): Promise<void>;
  /** Closes what the service worker shows of calls, except of `call`, which still rings. */
  settle(call: string | null): Promise<void>;
}

/** What the client needs from the place it runs in. */
/** Makes a small picture of a file, or `null` if it is no picture that can be read. */
export type Thumbnailer = (file: File) => Promise<string | null>;

export interface Platform {
  /** Shows the number of missed calls on the icon of the installed app; with 0 it clears the icon and
   * what the service worker shows of missed calls. */
  badge?(count: number): void;
  /** A suggestion; the person can change it. */
  readonly deviceName: string;
  /** Whether somebody can see the page. A call rings for a page that is visible. */
  isVisible(): boolean;
  onVisible(listener: () => void): () => void;
  /** Whether somebody looks at the page: visible and in front, with the focus. Only then do messages count as read,
   * and only otherwise does the system show who wrote. A window open behind others is not seen. Missing: as
   * `isVisible`. */
  isSeen?(): boolean;
  onSeen?(listener: () => void): () => void;
  /** The network has returned. */
  onOnline(listener: () => void): () => void;
  /** The computer has slept, and the clock that deadlines follow may have stood still. */
  onWake(listener: () => void): () => void;
  /** Whether this page only waits for a meeting, to become it. */
  readonly becomesMeeting: boolean;
  /** Opens such a page beside this one. Browsers allow it only directly in a click; if one refuses,
   * the link to the meeting remains. Returns what closes the page again. */
  openMeetingPage(): () => void;
  /** Whenever this page is opened with a one-time code in its address, also the first time. */
  onCode(listener: (code: string) => void): () => void;
  /** Removes the code from the address. */
  forgetCode(): void;
  /** Whenever the person asks from outside the page to see a conversation, as by a click on a notification of the
   * service worker. Missing where nothing can ask. */
  onOpenConversation?(listener: (id: string) => void): () => void;
  copy(text: string): Promise<void>;
  /** Shows the meeting in place of this page. */
  enter(link: string): void;
  /** What the meeting's page does when the person leaves: `closeOrReturn` in a tab of a browser,
   * `return` in an installed web app. Missing: it closes, as a window of the program's own. */
  readonly departure?: Departure;
  /** Closes this page. */
  leave(): void;
  /** Loads this page again, from the server. Missing where the client does not come from the server, as in
   * the desktop program, which has updates of its own. */
  reload?(): void;
  readonly sound: Sound;
  readonly notifications: Notifications;
  /** Makes a small picture of a picture the user chose to send; missing where there is none. */
  readonly thumbnail?: Thumbnailer;
  /** Missing where there is none, or where the program keeps its own connection. */
  readonly push?: Push;
  /** Runs `work` while no other page of this browser runs something with the same name. Waits for
   * that until `signal` ends it. */
  alone(name: string, signal: AbortSignal, work: () => Promise<void>): Promise<void>;
  /** Tells the other pages of this browser that the user wants silence for a call. */
  shareSilence(call: string): void;
  onSilence(listener: (call: string) => void): () => void;
}
