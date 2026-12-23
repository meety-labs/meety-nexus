import {
  ApiError,
  type Api,
  type AttachmentLimits,
  type ChatMessage,
  type MessagePage,
} from '../protocol';
import { DraftFiles, type DraftFile } from './draftFiles';
import { MessagePages } from './messagePages';
import type { Outbox, Outgoing } from './outbox';
import type { Thumbnailer } from './platform';
import type { UploadQueue } from './uploads';
import { OwnTyping } from './typing';
import { OneAtATime, repeat } from './work';

export type { Outgoing } from './outbox';

/** Messages on the screen: of a conversation, or of one thread in it. */
export interface TimelineState {
  /** Oldest first, also deleted ones, which have no text. In a thread the first one is the message it answers, once it is
   * known, whatever page of replies is loaded. */
  messages: readonly ChatMessage[];
  loaded: boolean;
  /** There are older messages that the user may read. */
  older: boolean;
  /** In the order in which they are sent. */
  outbox: readonly Outgoing[];
  /** It does not exist, or the user may not see it (any more). */
  gone: boolean;
  /** The IDs of members who are typing here now. */
  typing: readonly string[];
  /** For the next message. */
  files: readonly DraftFile[];
  /** New files for the message being edited. */
  editFiles: readonly DraftFile[];
}

/** When the desktop app cannot take a whole page. */
const smallPage = 10;

const emptyTimeline: TimelineState = {
  messages: [],
  loaded: false,
  older: false,
  outbox: [],
  gone: false,
  typing: [],
  files: [],
  editFiles: [],
};

/**
 * The messages of the conversation, or of one thread, for the screen. It puts together what others
 * own: the pages of messages and their changes (`MessagePages`), the messages on their way
 * (`Outbox`), the files of the draft and of an edit (`DraftFiles`), and the own typing.
 */
export class Timeline {
  readonly #api: Api;
  readonly #random: () => number;
  readonly #id: string;
  readonly #thread: string | null;
  readonly #changed: (state: TimelineState) => void;
  /** Messages not shown before; `first` for the first page. */
  readonly #heard: (messages: readonly ChatMessage[], first: boolean) => void;
  readonly #life = new AbortController();
  readonly #pages = new MessagePages();
  readonly #outbox: Outbox;
  readonly #draft: DraftFiles;
  readonly #editDraft: DraftFiles;
  readonly #typing: OwnTyping;
  /** In a thread: the message it answers, as the server last told it. */
  #root: ChatMessage | null = null;
  readonly #fetching = new OneAtATime(() => this.#fetch());
  #before: ((signal: AbortSignal) => Promise<void>) | undefined;
  #paging = new AbortController();
  #state: TimelineState;

  constructor(
    api: Api,
    random: () => number,
    id: string,
    thread: string | null,
    changed: (state: TimelineState) => void,
    heard: (messages: readonly ChatMessage[], first: boolean) => void,
    {
      outbox,
      uploads,
      thumbnail,
    }: { outbox: Outbox; uploads: UploadQueue; thumbnail?: Thumbnailer | undefined },
  ) {
    this.#api = api;
    this.#random = random;
    this.#id = id;
    this.#thread = thread;
    this.#changed = changed;
    this.#heard = heard;
    this.#outbox = outbox;
    this.#state = { ...emptyTimeline, outbox: outbox.items };
    const unwatch = outbox.watch({
      changed: () => this.#set({ outbox: outbox.items }),
      delivered: (message) => {
        this.#pages.add(message);
        this.#set({ messages: this.#shown(), outbox: outbox.items });
      },
    });
    this.#life.signal.addEventListener('abort', unwatch);
    const drafts = { thumbnail, queue: uploads, random };
    this.#draft = new DraftFiles(api, id, () => this.#set({ files: this.#draft.files }), drafts);
    this.#editDraft = new DraftFiles(
      api,
      id,
      () => this.#set({ editFiles: this.#editDraft.files }),
      drafts,
    );
    this.#typing = new OwnTyping(() => {
      this.#api.typing(this.#id, this.#thread).catch(() => undefined); // Only a notice.
    });
  }

  get state() {
    return this.#state;
  }

  get id() {
    return this.#id;
  }

  /** The message whose thread it is; `null` for the conversation. */
  get thread() {
    return this.#thread;
  }

  /** Ends when it is closed. */
  get signal() {
    return this.#life.signal;
  }

  /** The changes since what is on the screen. `before` runs first in the same attempt. One read at a time: asked
   * again while it reads, it reads once more afterwards. */
  fetch(before?: (signal: AbortSignal) => Promise<void>) {
    this.#before = before;
    return this.#fetching.run();
  }

  async #fetch() {
    const signal = this.#life.signal;
    const before = this.#before;
    await repeat(signal, this.#random, async () => {
      try {
        await before?.(signal);
        // Begun again while it was reading: then it reads again what is valid now.
        while (!signal.aborted && !(await this.#read(signal)));
      } catch (error) {
        if (error instanceof ApiError && error.status === 404 && !signal.aborted) {
          this.#beginAgain();
          this.#outbox.clear();
          this.#set({ messages: this.#shown(), loaded: true, gone: true });
        }
        throw error;
      }
    });
  }

  /** @returns whether the answer was taken in: not if it was begun again meanwhile. */
  async #read(signal: AbortSignal) {
    const pages = this.#pages;
    const { generation, version: since } = pages;
    const thread = this.#thread;
    let page: MessagePage;
    let first = since === null;
    if (since === null) {
      page = await this.#page({ thread }, signal);
    } else {
      const changes = await this.#api
        .messages(this.#id, { since, thread }, signal)
        .catch((error: unknown) => {
          if (error instanceof ApiError && error.tooLarge) return null;
          throw error;
        });
      if (changes?.complete) {
        page = changes;
      } else {
        // Too many changes: the newest page again, without the older ones.
        first = true;
        page = await this.#page({ thread }, signal);
      }
    }
    if (signal.aborted) return true;
    const known = new Set(pages.rows.map(({ id }) => id));
    const replies = this.#replies(page);
    if (!(first ? pages.newest(replies, generation) : pages.changes(replies, generation)))
      return false;
    this.#took(page);
    this.#set({ messages: this.#shown(), older: pages.older, loaded: true, gone: false });
    const news = pages.rows.filter(({ id }) => !known.has(id));
    if (news.length > 0) this.#heard(news, first);
    return true;
  }

  /**
   * The next fetch loads the newest page again, and answers to earlier requests are dropped: after
   * the history was cleared up to `floor`, for example.
   */
  restart(floor?: number) {
    this.#beginAgain(floor);
    this.#set({ messages: this.#shown(), older: this.#pages.older });
  }

  async older() {
    const pages = this.#pages;
    const before = pages.oldest;
    if (before === null || !pages.older) return;
    const { generation } = pages;
    const signal = AbortSignal.any([this.#paging.signal, this.#life.signal]);
    const page = await this.#page({ before, thread: this.#thread }, signal);
    if (signal.aborted || !pages.olderPage(this.#replies(page), generation, before)) return;
    this.#took(page);
    this.#set({ messages: this.#shown(), older: pages.older });
  }

  /** A page; one the desktop app cannot take comes again with fewer messages. */
  async #page(query: { before?: number; thread: string | null }, signal: AbortSignal) {
    try {
      return await this.#api.messages(this.#id, query, signal);
    } catch (error) {
      if (!(error instanceof ApiError && error.tooLarge)) throw error;
      return this.#api.messages(this.#id, { ...query, limit: smallPage }, signal);
    }
  }

  /** Files for the next message: uploaded at once. */
  attach(files: readonly File[], limits: AttachmentLimits) {
    this.#draft.add(files, limits);
  }

  detach(key: string) {
    this.#draft.remove(key);
  }

  /** New files for the message being edited: uploaded at once, too. */
  attachToEdit(files: readonly File[], limits: AttachmentLimits) {
    this.#editDraft.add(files, limits);
  }

  detachFromEdit(key: string) {
    this.#editDraft.remove(key);
  }

  /** Tries refused files of the draft, or of the edit, again. */
  retryFiles(inEdit = false) {
    (inEdit ? this.#editDraft : this.#draft).retry();
  }

  /** The message, or the edit, goes without its refused files. */
  leaveOutFailedFiles(inEdit = false) {
    (inEdit ? this.#editDraft : this.#draft).leaveOutFailed();
  }

  /** The IDs of the new files of the edit; `null` while some still upload or were refused. */
  get editUploads(): string[] | null {
    if (this.#editDraft.uploading || this.#editDraft.failed) return null;
    return this.#editDraft.files.flatMap((file) => (file.uploaded ? [file.uploaded.id] : []));
  }

  /** The edit is saved: its new files belong to the message now. */
  editSaved() {
    this.#editDraft.take();
  }

  /** The edit ends without saving: its new files go. */
  endEdit() {
    this.#editDraft.clear();
  }

  /** With the uploaded files; not while some still upload, or were refused and are not left out. */
  send(text: string) {
    if (this.#draft.uploading || this.#draft.failed) return;
    const attachments = this.#draft.take();
    if (!text.trim() && attachments.length === 0) return;
    this.#typing.sent();
    this.#outbox.add(text, attachments);
  }

  resend(requestId: string) {
    this.#outbox.resend(requestId);
  }

  discard(requestId: string) {
    this.#outbox.discard(requestId);
  }

  /** A message changed by the user. */
  show(message: ChatMessage) {
    if (message.id === this.#root?.id) this.#root = newer(this.#root, message);
    this.#pages.update(message);
    this.#set({ messages: this.#shown() });
  }

  /** The own user types: told at most every few seconds. */
  typed(now: number) {
    this.#typing.typed(now);
  }

  /** Who of the others types here now. */
  showTyping(users: readonly string[]) {
    const same =
      users.length === this.#state.typing.length &&
      users.every((user, index) => this.#state.typing[index] === user);
    if (!same) this.#set({ typing: users });
  }

  close() {
    this.#life.abort();
    this.#paging.abort();
    this.#draft.close();
    this.#editDraft.close();
  }

  /** In a thread: the replies of a page; the root is kept apart. */
  #replies(page: MessagePage): MessagePage {
    const root = this.#thread;
    return root === null
      ? page
      : { ...page, messages: page.messages.filter(({ id }) => id !== root) };
  }

  /** In a thread: the root as the page has it, if it is newer. Servers before 0.4.9 send it only among the messages. */
  #took(page: MessagePage) {
    if (this.#thread === null) return;
    const root = page.root ?? page.messages.find(({ id }) => id === this.#thread);
    if (root) this.#root = this.#root ? newer(this.#root, root) : root;
  }

  /** The rows for the screen: in a thread its root first. */
  #shown() {
    const rows = this.#pages.rows;
    return this.#root ? [this.#root, ...rows] : rows;
  }

  /** A new generation of pages; an older page on its way is no longer wanted. */
  #beginAgain(floor?: number) {
    this.#paging.abort();
    this.#paging = new AbortController();
    this.#pages.reset(floor);
  }

  #set(change: Partial<TimelineState>) {
    if (this.#life.signal.aborted) return;
    this.#state = { ...this.#state, ...change };
    this.#changed(this.#state);
  }
}

const newer = (known: ChatMessage, fresh: ChatMessage) =>
  fresh.changedIn >= known.changedIn ? fresh : known;
