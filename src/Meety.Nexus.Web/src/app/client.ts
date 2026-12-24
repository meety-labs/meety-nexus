import {
  ApiError,
  isOver,
  Session,
  waitAfter,
  type Api,
  type Call,
  type CallAction,
  type CallType,
  type Contact,
  type HistoryRule,
  type MemberRole,
  type MeetingOrder,
  type OwnAccount,
  type OwnDevice,
  type Person,
  WakeApi,
} from '../protocol';
import { Conversations, noConversations, type ConversationsState } from './conversations';
import { History, noHistory, type HistoryState } from './history';
import { Noticed } from './noticed';
import { Notifier } from './notifier';
import type { Notifications, Platform, ShownMessages, ToneName } from './platform';
import { Ringer } from './ringer';
import { Settings, type Ringing } from './settings';
import { Freshness } from './freshness';
import { Wakes, type WakeState } from './wakes';
import { Watched } from './watched';
import { pause, repeat, seenOf, untilVisible } from './work';

export interface ClientState {
  account: 'checking' | 'signedOut' | 'signedIn';
  /** While checking: the last attempt failed. The check goes on, or waits for `checkAgain`. */
  checkFailed: boolean;
  /** A one-time code from the address of the page. It is used only when the person says so. */
  offeredCode: string | null;
  user: Person | null;
  /** What the user has decided, and what the server offers. `null` until it is known, and always
   * with servers before 0.4.4. */
  own: OwnAccount | null;
  /** The IDs of people who are known to be connected. Nothing is known about the others. */
  online: ReadonlySet<string>;
  /** Without it the person cannot be called. */
  connected: boolean;
  /** The server has a newer build than this page: `reload` brings it. */
  newVersion: boolean;
  /** The present call, or the last one until it is closed. */
  call: Call | null;
  /** The time of the call is over, or the computer has slept, and the server has not said yet what
   * became of it. Until then nothing may look or sound as if it went on. */
  doubtful: boolean;
  /** To the meeting of a call that is ready on this device. It is a secret and stays in memory. */
  link: string | null;
  /** The user is in the call on another device already; the link enters with everything off. */
  alsoElsewhere: boolean;
  /** No link yet because the meeting is full; the client goes on asking until somebody leaves. */
  meetingFull: boolean;
  /** The ready call that the user wants to join on this device too, though it is not the call's. */
  joinsHere: string | null;
  history: HistoryState;
  /** Only where the server offers them; see `watchConversations` and `openConversation`. */
  conversations: ConversationsState;
  /** The personal directory, by name. `null` until it is known; see `watchContacts`. */
  contacts: readonly Contact[] | null;
  /** The newest first. `null` until they are known; see `watchDevices`. */
  devices: readonly OwnDevice[] | null;
  /** How incoming calls ring. `null` until it is known. */
  ringing: Ringing | null;
  /** The call that the user does not want to hear any more. */
  silenced: string | null;
  /** The browser allows no sound before the user has done something on the page. */
  soundBlocked: boolean;
  /** Whether the system may show incoming calls. */
  notifications: Notifications['permission'];
  /** Whether the server wakes this browser for calls while no page is open. */
  wakes: WakeState;
}

const startAttempts = 3;
/** Seconds before a meeting link expires when the client asks for a new one. */
const linkMargin = 60;
const longestWaitForCall = 10_000;
const alreadySignedIn = 'urn:meety-nexus:already-signed-in';
const noOne: ReadonlySet<string> = new Set();
const nobody: ClientState = {
  account: 'checking',
  checkFailed: false,
  offeredCode: null,
  user: null,
  own: null,
  online: noOne,
  connected: false,
  newVersion: false,
  call: null,
  doubtful: false,
  link: null,
  alsoElsewhere: false,
  meetingFull: false,
  joinsHere: null,
  history: noHistory,
  conversations: noConversations,
  contacts: null,
  devices: null,
  ringing: null,
  silenced: null,
  soundBlocked: false,
  notifications: 'impossible',
  wakes: 'impossible',
};

/** What a person does with Nexus on this device. It knows neither the page nor its views. */
export class Client {
  readonly #api: Api;
  readonly #platform: Platform;
  readonly #openWanted = new Set<(id: string) => void>();
  readonly #random: () => number;
  readonly #listeners = new Set<() => void>();
  #state = nobody;
  #life = new AbortController();
  #session: Session | null = null;
  /** Starts the check whether this device is signed in, again; set while it runs. */
  #check: (() => void) | null = null;
  /** The call whose link is known or being fetched. */
  #joining: string | null = null;
  /** Fetches a new link for the call being joined before the one held expires; see `#fetchLink`. */
  #renewal: { timer: ReturnType<typeof setTimeout>; now: () => void } | null = null;
  #slept = false;
  #deadline: ReturnType<typeof setTimeout> | undefined;
  readonly #history: History;
  readonly #conversations: Conversations;
  /** From the session: another number, look at the conversations again. */
  #conversationNews: number | null = null;
  #conversationsChanged: readonly string[] | null = null;
  /** The user's revision for which the history was fetched. */
  #historyRevision: number | null = null;
  readonly #contacts: Watched<Contact[]>;
  readonly #devices: Watched<OwnDevice[]>;
  readonly #own: Watched<OwnAccount>;
  readonly #online: Watched<string[]>;
  readonly #settings: Settings;
  readonly #noticed = new Noticed();
  readonly #ringer: Ringer;
  readonly #notifier: Notifier;
  readonly #wakes: Wakes;
  readonly #freshness: Freshness | null;
  #wasConnected = false;

  /** @param wakeApi Only where the platform has `push`. */
  constructor(
    api: Api,
    platform: Platform,
    random: () => number = Math.random,
    wakeApi: WakeApi | undefined = platform.push && new WakeApi(),
  ) {
    this.#api = api;
    this.#platform = platform;
    this.#random = random;
    this.#history = new History(api, platform, random, (history) =>
      this.#update({ history }, this.#life.signal),
    );
    this.#conversations = new Conversations(
      api,
      platform,
      random,
      (conversations) => this.#update({ conversations }, this.#life.signal),
      {
        me: () => this.#state.user?.id ?? null,
        incoming: (heard) => {
          this.#messageSound();
          this.#showMessages(heard);
        },
      },
    );
    this.#contacts = new Watched(
      (signal) => api.directory(signal),
      random,
      (contacts) => this.#update({ contacts }, this.#life.signal),
    );
    this.#devices = new Watched(
      (signal) => api.devices(signal),
      random,
      (devices) => this.#update({ devices }, this.#life.signal),
    );
    this.#own = new Watched(
      (signal) => api.account(signal),
      random,
      // It also has the name and the picture of now.
      (own) => {
        this.#update(own ? { own, user: own.user } : { own }, this.#life.signal);
        this.#followConversations();
      },
    );
    this.#online = new Watched(
      (signal) => api.presence(signal),
      random,
      (ids) => this.#update({ online: ids ? new Set(ids) : noOne }, this.#life.signal),
    );
    this.#ringer = new Ringer(platform, this.#noticed);
    this.#notifier = new Notifier(platform, this.#noticed);
    this.#settings = new Settings(api, random, (ringing) => {
      this.#update({ ringing }, this.#life.signal);
      this.#ring();
    });
    this.#wakes = new Wakes(wakeApi, platform.push, (wakes) =>
      this.#update({ wakes }, this.#life.signal),
    );
    this.#freshness = platform.reload
      ? new Freshness(
          (signal) => api.build(signal),
          () => this.#update({ newVersion: true }, this.#life.signal),
        )
      : null;
  }

  /** Loads the newer build of the page. */
  reload = () => this.#platform.reload?.();

  get deviceName() {
    return this.#platform.deviceName;
  }

  get becomesMeeting() {
    return this.#platform.becomesMeeting;
  }

  getState = () => this.#state;

  subscribe = (listener: () => void) => {
    this.#listeners.add(listener);
    return () => {
      this.#listeners.delete(listener);
    };
  };

  /** Finds out whether this device is signed in. Returns what ends the work again. */
  start = () => {
    this.#life = new AbortController();
    const { signal } = this.#life;
    const forget = this.#platform.onVisible(() => {
      this.#session?.check();
      this.#history.seenAgain();
    });
    const forgetOnline = this.#platform.onOnline(() => {
      this.#session?.check();
      this.checkAgain();
    });
    const forgetWake = this.#platform.onWake(() => {
      this.checkAgain();
      this.#slept = true;
      this.#renewal?.now(); // Timers may have stood still: the link held may have expired.
      this.#session?.renew();
      this.#doubt();
    });
    const forgetCode = this.#platform.onCode((offeredCode) =>
      this.#update({ offeredCode }, signal),
    );
    const { sound, notifications } = this.#platform;
    const showPermission = () => this.#update({ notifications: notifications.permission }, signal);
    showPermission();
    const forgetPermission = notifications.onChange(showPermission);
    const showSound = () => this.#update({ soundBlocked: sound.possible && !sound.ready }, signal);
    showSound();
    const forgetSound = sound.onReady(showSound);
    const forgetSilence = this.#platform.onSilence((call) => this.#silence(call));
    const waiting = setTimeout(() => {
      if (this.becomesMeeting && !this.#state.call) {
        this.#finish(() => this.#platform.leave());
      }
    }, longestWaitForCall);
    let checking = new AbortController();
    this.#check = () => {
      checking.abort();
      checking = new AbortController();
      const attempt = AbortSignal.any([signal, checking.signal]);
      const failed = () => {
        if (!attempt.aborted) this.#update({ checkFailed: true }, signal);
      };
      void repeat(attempt, this.#random, async () => {
        try {
          const { user } = await this.#api.me(attempt);
          if (attempt.aborted) return;
          this.#check = null;
          this.#update({ checkFailed: false }, signal);
          this.#signedIn(user, signal);
        } catch (error) {
          if (error instanceof ApiError && error.signedOut) {
            if (attempt.aborted) return;
            this.#check = null;
            this.#update({ account: 'signedOut', checkFailed: false }, signal);
            return;
          }
          failed();
          throw error;
        }
        // An answer that another attempt cannot change (404), or a fault: it waits for `checkAgain`.
      }).then(() => this.#state.account === 'checking' && failed(), failed);
    };
    this.#check();
    return () => {
      this.#life.abort();
      clearTimeout(waiting);
      forget();
      forgetOnline();
      forgetWake();
      forgetCode();
      forgetSound();
      forgetSilence();
      forgetPermission();
      checking.abort();
      this.#check = null;
      this.#session?.stop();
      this.#session = null;
      this.#joining = null;
      this.#stopRenewal();
      this.#forgetUser();
      this.#state = nobody;
    };
  };

  /** While the device is still being checked: try now instead of waiting. */
  checkAgain = () => {
    if (this.#state.account === 'checking' && this.#state.checkFailed) {
      this.#check?.();
    }
  };

  signIn = async (code: string, deviceName: string) => {
    const { signal } = this.#life;
    let answer;
    try {
      answer = await this.#api.signIn(code, deviceName, signal);
      this.dropCode();
    } catch (error) {
      if (!(error instanceof ApiError && error.type === alreadySignedIn)) {
        throw error;
      }
      answer = await this.#api.me(signal); // In another tab. The code is still unused.
    }
    this.#signedIn(answer.user, signal);
  };

  /** Makes an account with an invitation, and this device is signed in to it. */
  register = async (code: string, loginName: string, displayName: string, deviceName: string) => {
    const { signal } = this.#life;
    let answer;
    try {
      answer = await this.#api.register(code, loginName, displayName, deviceName, signal);
      this.dropCode();
    } catch (error) {
      if (!(error instanceof ApiError && error.type === alreadySignedIn)) {
        throw error;
      }
      answer = await this.#api.me(signal); // In another tab. The invitation is still open.
    }
    this.#signedIn(answer.user, signal);
  };

  /** The invitation behind a code, or `null` if it is none that can be used (or the server does not know invitations). */
  checkInvitation = (code: string, signal: AbortSignal) =>
    this.#api.checkInvitation(code, signal).catch(() => null);

  /** The code from the address is not wanted, or used. */
  dropCode = () => {
    this.#platform.forgetCode();
    this.#update({ offeredCode: null }, this.#life.signal);
  };

  version = (signal?: AbortSignal) => this.#api.version(signal);

  /** Whether this server sends codes to sign in by e-mail. */
  signsInByEmail = (signal: AbortSignal) => this.#api.signInByEmail(signal).catch(() => false); // Servers before 0.4.4 do not know the question.

  requestSignInCode = (address: string) => this.#api.requestSignInCode(address);

  /** Keeps `own` up to date until the returned function is called. */
  watchOwn = () => this.#own.watch();

  showPresence = (shows: boolean) => this.#api.showPresence(shows);
  removePhotoLocation = (remove: boolean) => this.#api.removePhotoLocation(remove);
  notifyMessages = (on: boolean) => this.#api.notifyMessages(on);

  requestEmail = (address: string) => this.#api.requestEmail(address);

  confirmEmail = (code: string) => this.#api.confirmEmail(code);

  withdrawEmail = () => this.#api.withdrawEmail();

  removeEmail = () => this.#api.removeEmail();

  /** A small PNG or JPEG. */
  setPicture = (file: Blob) => this.#api.setPicture(file);

  removePicture = () => this.#api.removePicture();

  gravatar = () => this.#api.gravatar();

  /** The link to a new meeting. Keep it only in memory. */
  createMeeting = (order?: MeetingOrder) => this.#api.createMeeting(order);

  /** Joins a ready call on this device, also when another device of the user took it. */
  joinHere = (id: string) => {
    this.#update({ joinsHere: id }, this.#life.signal);
    if (this.#session) {
      this.#follow(this.#session, this.#life.signal);
    }
  };

  /** A personal link for another browser, or what is true now if there is none. Anyone with it can
   * join as the user while it is valid: show it on request only, and keep it only in memory. */
  linkForAnotherDevice = (id: string) => this.#api.joinElsewhere(id, this.#life.signal);

  /** Keeps `online` up to date until the returned function is called. */
  watchOnline = () => this.#online.watch();

  /** Keeps the personal directory up to date until the returned function is called. */
  watchContacts = () => this.#contacts.watch();

  /** The list of calls is on the screen until the returned function is called. Only then the missed
   * calls count as seen. */
  lookAtHistory = () => this.#history.look();

  addContact = (userId: string) => this.#api.addToDirectory(userId);

  /** The list of conversations is on the screen until the returned function is called. */
  watchConversations = () => this.#conversations.watch();

  moreConversations = () => this.#conversations.more();

  /** One conversation is on the screen until the returned function is called. Its messages are
   * read then. Unsent ones go on to be sent after it closes, until signing out. */
  openConversation = (id: string) => this.#conversations.open(id);

  /** Beside the open conversation, until the returned function is called. */
  openThread = (root: string) => this.#conversations.openThread(root);

  /** `inThread`: of the open thread rather than the conversation; the same below. */
  olderMessages = (inThread = false) => this.#conversations.older(inThread);

  sendMessage = (text: string, inThread = false) => this.#conversations.send(text, inThread);

  /** Files for the next message, uploaded at once; nothing if the server takes none. */
  attachFiles = (files: readonly File[], inThread = false) => {
    const limits = this.#state.own?.features.attachments;
    if (limits) this.#conversations.attach(files, limits, inThread);
  };

  detachFile = (key: string, inThread = false) => this.#conversations.detach(key, inThread);

  /** Refused files of the draft, or with `inEdit` of the edit, are tried again. */
  retryFiles = (inThread = false, inEdit = false) =>
    this.#conversations.retryFiles(inThread, inEdit);

  /** The message, or the edit, goes without its refused files. */
  leaveOutFailedFiles = (inThread = false, inEdit = false) =>
    this.#conversations.leaveOutFailedFiles(inThread, inEdit);

  /** Where the browser gets a file of a message, with its cookie; `inline` shows a picture. */
  attachmentUrl = (conversationId: string, attachmentId: string, inline = false) =>
    this.#api.attachmentUrl(conversationId, attachmentId, inline);

  resendMessage = (requestId: string, inThread = false) =>
    this.#conversations.resend(requestId, inThread);

  discardMessage = (requestId: string, inThread = false) =>
    this.#conversations.discard(requestId, inThread);

  /** The user types: the others see it for a few seconds. */
  typed = (inThread = false) => this.#conversations.typed(inThread);

  /** With `keep`, the files the message keeps; new files of the edit join them. `revision`: what the edit began from. */
  editMessage = (
    messageId: string,
    revision: number,
    text: string,
    keep?: readonly string[],
    inThread = false,
  ) => this.#conversations.edit(messageId, revision, text, keep, inThread);

  attachToEdit = (files: readonly File[], inThread = false) => {
    const limits = this.#state.own?.features.attachments;
    if (limits) this.#conversations.attachToEdit(files, limits, inThread);
  };

  detachFromEdit = (key: string, inThread = false) =>
    this.#conversations.detachFromEdit(key, inThread);

  endEdit = (inThread = false) => this.#conversations.endEdit(inThread);

  /** Puts an emoji on a message, or takes it away. */
  react = (messageId: string, emoji: string, on: boolean) =>
    this.#conversations.react(messageId, emoji, on);

  deleteMessage = (messageId: string) => this.#conversations.delete(messageId);

  /** @returns the ID of the one conversation with this person. */
  openDirect = async (userId: string) =>
    this.#changedConversations((await this.#api.openDirect(userId)).id);

  /** @returns its ID. */
  createGroup = async (name: string, members: string[], history: HistoryRule) =>
    this.#changedConversations((await this.#api.createGroup(name, members, history)).id);

  /** By its owners. `name: ''` removes the name. */
  changeConversation = async (id: string, change: { name?: string; history?: HistoryRule }) => {
    await this.#api.changeConversation(id, change);
    this.#conversations.refresh();
  };

  addMembers = async (id: string, users: string[]) => {
    await this.#api.addMembers(id, users);
    this.#conversations.refresh();
  };

  setMemberRole = async (id: string, userId: string, role: MemberRole) => {
    await this.#api.setRole(id, userId, role);
    this.#conversations.refresh();
  };

  /** Of the open conversation, for the own user only, up to the newest message on the screen. */
  clearConversation = () => this.#conversations.clear();

  /** For everybody: owners of a group, either member of a direct conversation. */
  deleteConversation = (id: string) => this.#conversations.deleteConversation(id);

  /** Also to leave, with the own ID. */
  removeMember = async (id: string, userId: string) => {
    await this.#api.removeMember(id, userId);
    this.#conversations.refresh();
  };

  removeContact = (userId: string) => this.#api.removeFromDirectory(userId);

  /** Of the own user. Keeps the list up to date until the returned function is called. */
  watchDevices = () => this.#devices.watch();

  renameDevice = (id: string, name: string) => this.#api.renameDevice(id, name);

  /** Another device of the own user. */
  removeDevice = (id: string) => this.#api.removeDevice(id).catch(unlessGone);

  /** For another device of the own user. Keep it only in memory. */
  createCode = () => this.#api.createCode();

  copy = (text: string) => this.#platform.copy(text);

  /** This device, in all pages of the browser. */
  signOut = async () => {
    const { signal } = this.#life;
    try {
      await this.#api.signOut();
    } catch (error) {
      if (!(error instanceof ApiError && error.signedOut)) {
        throw error;
      }
    }
    if (!signal.aborted) {
      this.#session?.stop();
      this.#signedOut(signal);
    }
  };

  search = (text: string, signal?: AbortSignal) => this.#api.search(text, signal);

  /** All calls that are over, or only missed ones. */
  filterHistory = (missedOnly: boolean) => this.#history.filter(missedOnly);

  olderCalls = () => this.#history.older();

  /** For this user on all devices. The other people keep the calls in their history. */
  clearHistory = () => this.#history.clear();

  /** This call is not heard any more in this browser. It goes on, and other devices go on ringing. */
  silence = (id: string) => {
    this.#silence(id);
    this.#platform.shareSilence(id);
  };

  /** For all devices. Other clients respect `sound`, but have tones of their own. */
  changeRinging = (change: Partial<Ringing>) => this.#settings.change(change);

  /** Call this directly in a click. */
  /** Once, to choose a tone: for calls or for messages. */
  previewTone = (tone: ToneName) => this.#ringer.preview(tone);

  /** Call this directly in a click. */
  allowSound = () => this.#platform.sound.unlock();

  /** Call this directly in a click. */
  allowNotifications = () => this.#platform.notifications.ask();

  /** Call this directly in a click: it may ask for permission. */
  turnOnWakes = () => this.#wakes.turnOn();

  turnOffWakes = () => this.#wakes.turnOff();

  /** Call this directly in the click: it also opens the page that becomes the meeting. */
  call = (userId: string, type: CallType) => this.#withMeetingPage(() => this.#call(userId, type));

  /** Like `call`, if the action is to accept. */
  act = (id: string, action: Exclude<CallAction, 'ringing'>) => {
    if (action === 'accept' || action === 'decline') {
      this.silence(id); // At once, not only when the server has answered.
    }
    const work = async () => {
      await this.#inSession((session) => session.act(id, action));
    };
    return action === 'accept' ? this.#withMeetingPage(work) : work();
  };

  /** Work of the present session. If the session ends meanwhile (signed out, another account),
   * its requests are cancelled and their outcome no longer concerns the user. */
  async #inSession(work: (session: Session) => Promise<unknown>) {
    const session = this.#session;
    if (!session) {
      return;
    }
    try {
      await work(session);
    } catch (error) {
      if (!session.signal.aborted) {
        throw error;
      }
    }
  }

  async #withMeetingPage(work: () => Promise<void>) {
    const close = this.#platform.openMeetingPage();
    try {
      await work();
    } catch (error) {
      close();
      throw error;
    }
  }

  /** Repeated with the same ID if no answer comes, so there is never a second call; only in the
   * session that began it, so never for another account. */
  #call(userId: string, type: CallType) {
    return this.#inSession(async (session) => {
      const order = { requestId: crypto.randomUUID(), userId, type };
      for (let attempt = 1; ; attempt++) {
        try {
          await session.call(order);
          return;
        } catch (error) {
          if (!(error instanceof ApiError && error.status === 0) || attempt === startAttempts) {
            throw error;
          }
          await pause(waitAfter(attempt, this.#random), session.signal);
        }
      }
    });
  }

  /** Removes a call that is over from the screen. */
  close = (id: string) => this.#session?.dismiss(id);

  /** Call this when an incoming call has appeared on the page. As soon as somebody can notice
   * it here, the server is told that it rings. Returns what stops this. */
  present = (id: string) => {
    const stop = new AbortController();
    const signal = AbortSignal.any([stop.signal, this.#life.signal]);
    void repeat(signal, this.#random, async () => {
      await Promise.race([untilVisible(this.#platform, signal), this.#noticed.until(id, signal)]);
      if (!signal.aborted) {
        await this.#session?.act(id, 'ringing');
      }
    });
    return () => stop.abort();
  };

  #signedIn(user: Person, signal: AbortSignal) {
    if (signal.aborted) {
      return;
    }
    const session = new Session(this.#api, this.#random);
    this.#session?.stop();
    this.#session = session;
    this.#update({ account: 'signedIn', user }, signal);
    session.subscribe(() => this.#follow(session, signal));
    session.onTyping((typing) => {
      if (session === this.#session && !signal.aborted) this.#conversations.typing(typing);
    });
    session.start();
    void repeat(session.signal, this.#random, () => this.#wakes.follow(session.signal)).catch(
      () => undefined, // Without it the browser is not woken; everything else works.
    );
  }

  #signedOut(signal: AbortSignal) {
    this.#wakes.forget();
    this.#session = null;
    this.#joining = null;
    this.#stopRenewal();
    this.#forgetUser();
    const { soundBlocked, notifications, offeredCode } = this.#state;
    this.#update(
      { ...nobody, account: 'signedOut', soundBlocked, notifications, offeredCode },
      signal,
    );
  }

  #follow(session: Session, signal: AbortSignal) {
    if (session !== this.#session || signal.aborted) {
      return;
    }
    const {
      connection,
      upToDate,
      call,
      revision,
      settingsVersion,
      presence,
      conversations,
      changedConversations,
    } = session.getSnapshot();
    if (connection === 'signedOut') {
      this.#signedOut(signal);
      return;
    }
    if (this.becomesMeeting && (call ? isElsewhereOrOver(call) : this.#state.call)) {
      this.#finish(() => this.#platform.leave());
      return;
    }
    const joinable =
      call?.state === 'ready' && (call.onThisDevice || this.#state.joinsHere === call.id)
        ? call.id
        : null;
    const link = joinable === this.#joining ? this.#state.link : null;
    const alsoElsewhere = link !== null && this.#state.alsoElsewhere;
    const meetingFull =
      joinable !== null && joinable === this.#joining && link === null && this.#state.meetingFull;
    const joinsHere = call?.state === 'ready' ? this.#state.joinsHere : null;
    this.#slept &&= !upToDate;
    this.#update(
      { connected: connection === 'connected', call, link, alsoElsewhere, meetingFull, joinsHere },
      signal,
    );
    if (connection === 'connected' && !this.#wasConnected) {
      void this.#freshness?.check(signal);
    }
    this.#wasConnected = connection === 'connected';
    this.#settings.follow(connection === 'connected' ? settingsVersion : null);
    this.#contacts.follow(connection === 'connected' ? revision : null);
    this.#devices.follow(connection === 'connected' ? revision : null);
    this.#own.follow(connection === 'connected' ? revision : null);
    if (presence === null && this.#state.online.size > 0) {
      this.#update({ online: noOne }, signal); // Without a connection nobody knows.
    }
    this.#online.follow(presence);
    this.#conversationNews = conversations;
    this.#conversationsChanged = changedConversations;
    this.#followConversations();
    this.#doubt();
    this.#followHistory(connection === 'connected' && (!call || isOver(call)) ? revision : null);
    if (joinable !== this.#joining) {
      this.#joining = joinable;
      this.#stopRenewal();
      if (joinable) {
        void this.#fetchLink(joinable, signal);
      }
    }
  }

  /** The page that becomes the meeting does one last thing. What happens to the call while the
   * browser carries it out must not change it. */
  #finish(last: () => void) {
    if (!this.#life.signal.aborted) {
      this.#life.abort();
      clearTimeout(this.#deadline);
      this.#stopRenewal();
      this.#session?.stop();
      this.#ringer.stop();
      this.#notifier.stop();
      last();
    }
  }

  /** Servers that do not offer them refuse every request: it waits for the account. */
  #followConversations() {
    const on = this.#state.own?.features.messages && !this.becomesMeeting;
    this.#conversations.follow(on ? this.#conversationNews : null, this.#conversationsChanged);
  }

  /** @param revision `null` while the history is not on the screen or cannot be fetched. */
  #followHistory(revision: number | null) {
    if (revision === this.#historyRevision || this.becomesMeeting) {
      return;
    }
    this.#historyRevision = revision;
    if (revision === null) {
      this.#history.stop();
    } else {
      this.#history.refresh();
    }
  }

  /** Looks again when the time of the call is over: without a connection nobody else says so. */
  #doubt() {
    clearTimeout(this.#deadline);
    if (this.#life.signal.aborted) {
      return;
    }
    const { call } = this.#state;
    const left =
      call && !isOver(call) && call.endsAt !== null ? call.endsAt - performance.now() : null;
    const doubtful = left !== null && (this.#slept || left <= 0);
    if (doubtful !== this.#state.doubtful) {
      this.#update({ doubtful }, this.#life.signal);
    }
    if (left !== null && left > 0) {
      this.#deadline = setTimeout(() => this.#doubt(), left);
    }
    this.#ring();
  }

  #forgetUser() {
    clearTimeout(this.#deadline);
    this.#slept = false;
    this.#historyRevision = null;
    this.#conversationNews = null;
    this.#history.forget();
    this.#conversations.forget();
    this.#contacts.forget();
    this.#devices.forget();
    this.#own.forget();
    this.#online.forget();
    this.#settings.forget();
    this.#ringer.stop();
    this.#notifier.stop();
  }

  /** Whenever the person asks to see a conversation: a click on a notification of new messages, here or of the
   * service worker. */
  onOpenConversation(listener: (id: string) => void) {
    this.#openWanted.add(listener);
    const stop = this.#platform.onOpenConversation?.(listener);
    return () => {
      this.#openWanted.delete(listener);
      stop?.();
    };
  }

  /** While this page is out of sight, the system shows who wrote; the service worker does it while no page is
   * connected. */
  #showMessages(heard: ShownMessages[]) {
    const { notifications } = this.#platform;
    if (
      heard.length === 0 ||
      seenOf(this.#platform).isVisible() ||
      this.becomesMeeting ||
      this.#state.own?.notifiesMessages === false ||
      !(notifications.showsMessages ?? notifications.permission === 'granted')
    ) {
      return;
    }
    for (const messages of heard) {
      notifications.showMessages?.(messages, () =>
        this.#openWanted.forEach((listener) => listener(messages.conversation)),
      );
    }
  }

  /** A new message: a short sound, unless the user wants none, or a call rings. */
  #messageSound() {
    const { ringing, call, doubtful } = this.#state;
    const ringingNow =
      !!call && !doubtful && ['connecting', 'notified', 'ringing'].includes(call.state);
    if (ringing?.messageSound && !ringingNow && !this.becomesMeeting) {
      void this.#platform.sound.play(ringing.messageTone, this.#life.signal, true);
    }
  }

  #ring() {
    if (!this.#life.signal.aborted) {
      const { call, doubtful, ringing, silenced } = this.#state;
      const present = doubtful ? null : call;
      this.#ringer.follow(present, ringing, silenced);
      this.#notifier.follow(present, ringing, silenced);
    }
  }

  #silence(call: string) {
    this.#update({ silenced: call }, this.#life.signal);
    this.#ring();
  }

  #fetchLink(id: string, signal: AbortSignal) {
    return repeat(signal, this.#random, async () => {
      if (this.#joining !== id) {
        return;
      }
      // If the call has moved on instead, the event stream says so.
      let answer: Awaited<ReturnType<Api['join']>>;
      try {
        answer = await this.#api.join(id, this.#platform.departure, signal);
      } catch (error) {
        if (this.#joining === id) {
          this.#update({ meetingFull: isMeetingFull(error) }, signal);
        }
        throw error; // `repeat` asks again after the time the server names.
      }
      if (this.#joining === id && 'url' in answer) {
        this.#update(
          { link: answer.url, alsoElsewhere: answer.alsoElsewhere, meetingFull: false },
          signal,
        );
        this.#renewLink(id, answer.expiresInSeconds, signal);
        if (this.becomesMeeting) {
          this.#finish(() => this.#platform.enter(answer.url));
        }
      }
    });
  }

  /** A link is only good for entering while it is valid: a minute before it expires the client asks for a new one, and
   * shows the old one meanwhile. After the computer has slept, `now` drops it at once and asks. */
  #renewLink(id: string, expiresInSeconds: number, signal: AbortSignal) {
    this.#stopRenewal();
    const again = (drop: boolean) => {
      this.#stopRenewal();
      if (this.#joining !== id || signal.aborted) {
        return;
      }
      if (drop) {
        this.#update({ link: null, alsoElsewhere: false }, signal);
      }
      void this.#fetchLink(id, signal);
    };
    const timer = setTimeout(() => again(false), Math.max(0, expiresInSeconds - linkMargin) * 1000);
    this.#renewal = { timer, now: () => again(true) };
  }

  #stopRenewal() {
    if (this.#renewal) {
      clearTimeout(this.#renewal.timer);
      this.#renewal = null;
    }
  }

  /** What the user has changed is fetched at once; the event stream would say it, too. */
  #changedConversations(answer: string) {
    this.#conversations.refresh();
    return answer;
  }

  #update(change: Partial<ClientState>, signal: AbortSignal) {
    if (!signal.aborted) {
      this.#state = { ...this.#state, ...change };
      this.#listeners.forEach((listener) => listener());
    }
  }
}

const isElsewhereOrOver = (call: Call) =>
  isOver(call) || (['provisioning', 'ready'].includes(call.state) && !call.onThisDevice);

const isMeetingFull = (error: unknown) =>
  error instanceof ApiError && error.type === 'urn:meety-nexus:meeting-full';

/** Somebody else was faster. */
const unlessGone = (error: unknown) => {
  if (!(error instanceof ApiError && error.status === 404)) {
    throw error;
  }
};
