import {
  ApiError,
  waitAfter,
  type Api,
  type Attachment,
  type AttachmentLimits,
  type ChatMessage,
} from '../protocol';
import { DraftFiles, type DraftFile } from './draftFiles';
import type { Thumbnailer } from './platform';
import { pause, repeat } from './work';

/** A message that the server has not confirmed yet. */
export interface Outgoing {
  requestId: string;
  text: string;
  /** Uploaded already. */
  attachments: readonly Attachment[];
  /** The problem type of a refusal. It waits for `resend` or `discard`; the ones after it wait, too. */
  refused: string | null;
}

/** Messages on the screen: of a conversation, or of one thread in it. */
export interface TimelineState {
  /** Oldest first, also deleted ones, which have no text. In a thread the first one is the message it answers. */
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

/** How often the own typing is told. */
const typingTold = 3_000;

/** Statuses after which another attempt may succeed. */
const passing = (error: ApiError) =>
  error.status === 0 || error.status === 408 || error.status === 429 || error.status >= 500;

/**
 * The messages of the conversation, or of one thread: fetched, caught up with the changes since the
 * version on the screen, and sent in order from an outbox.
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
  readonly #draft: DraftFiles;
  readonly #editDraft: DraftFiles;
  #loading = new AbortController();
  #state: TimelineState;
  #version: number | null = null;
  #sending = false;
  #toldTyping = -Infinity;

  constructor(
    api: Api,
    random: () => number,
    id: string,
    thread: string | null,
    changed: (state: TimelineState) => void,
    heard: (messages: readonly ChatMessage[], first: boolean) => void,
    thumbnail?: Thumbnailer,
  ) {
    this.#api = api;
    this.#random = random;
    this.#id = id;
    this.#thread = thread;
    this.#changed = changed;
    this.#heard = heard;
    this.#state = emptyTimeline;
    this.#draft = new DraftFiles(
      api,
      id,
      () => this.#set({ ...this.#state, files: this.#draft.files }),
      thumbnail,
    );
    this.#editDraft = new DraftFiles(
      api,
      id,
      () => this.#set({ ...this.#state, editFiles: this.#editDraft.files }),
      thumbnail,
    );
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

  /** The changes since what is on the screen. `before` runs first in the same attempt. */
  async fetch(before?: (signal: AbortSignal) => Promise<void>) {
    this.#loading.abort();
    const loading = (this.#loading = new AbortController());
    const signal = AbortSignal.any([loading.signal, this.#life.signal]);
    await repeat(signal, this.#random, async () => {
      try {
        await before?.(signal);
        const since = this.#version;
        const thread = this.#thread;
        let page = await this.#api.messages(
          this.#id,
          since === null ? { thread } : { since, thread },
          signal,
        );
        // Too many changes: the newest page again, without the older ones.
        const fresh = since === null || !page.complete;
        if (since !== null && !page.complete) {
          page = await this.#api.messages(this.#id, { thread }, signal);
        }
        if (signal.aborted) return;
        this.#version = page.version;
        const known = new Set(this.#state.messages.map(({ id }) => id));
        const news = page.messages.filter(({ id }) => !known.has(id));
        const messages = fresh ? page.messages : merged(this.#state.messages, page.messages);
        this.#set({
          ...this.#state,
          messages,
          older: fresh ? !page.complete && page.messages.length > 0 : this.#state.older,
          loaded: true,
          gone: false,
        });
        if (news.length > 0) this.#heard(news, fresh);
      } catch (error) {
        if (error instanceof ApiError && error.status === 404 && !signal.aborted) {
          this.#set({ ...this.#state, loaded: true, gone: true, outbox: [] });
        }
        throw error;
      }
    });
  }

  /** The next fetch loads the newest page again, for example after the history was cleared. */
  restart() {
    this.#version = null;
  }

  async older() {
    const first = this.#state.messages[0];
    if (!first || !this.#state.older) return;
    const page = await this.#api.messages(
      this.#id,
      { before: first.sequence, thread: this.#thread },
      this.#life.signal,
    );
    if (this.#life.signal.aborted) return;
    this.#set({
      ...this.#state,
      messages: merged(this.#state.messages, page.messages),
      older: !page.complete,
    });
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

  /** The IDs of the new files of the edit; `null` while some still upload. */
  get editUploads(): string[] | null {
    if (this.#editDraft.uploading) return null;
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

  /** With the uploaded files; not while some still upload. */
  send(text: string) {
    if (this.#draft.uploading) return;
    const attachments = this.#draft.take();
    if (!text.trim() && attachments.length === 0) return;
    const outgoing: Outgoing = { requestId: crypto.randomUUID(), text, attachments, refused: null };
    this.#set({ ...this.#state, outbox: [...this.#state.outbox, outgoing] });
    this.#toldTyping = -Infinity; // The next typing is new.
    void this.#drain();
  }

  resend(requestId: string) {
    this.#changeOutbox(requestId, (item) => ({ ...item, refused: null }));
    void this.#drain();
  }

  discard(requestId: string) {
    this.#set({
      ...this.#state,
      outbox: this.#state.outbox.filter((item) => item.requestId !== requestId),
    });
    void this.#drain();
  }

  /** A message changed by the user. */
  show(message: ChatMessage) {
    if (this.#state.messages.some(({ id }) => id === message.id)) {
      this.#set({ ...this.#state, messages: merged(this.#state.messages, [message]) });
    }
  }

  /** The own user types: told at most every few seconds. */
  typed(now: number) {
    if (now - this.#toldTyping < typingTold) return;
    this.#toldTyping = now;
    this.#api.typing(this.#id, this.#thread).catch(() => undefined); // Only a notice.
  }

  /** Who of the others types here now. */
  showTyping(users: readonly string[]) {
    const same =
      users.length === this.#state.typing.length &&
      users.every((user, index) => this.#state.typing[index] === user);
    if (!same) this.#set({ ...this.#state, typing: users });
  }

  close() {
    this.#life.abort();
    this.#loading.abort();
    this.#draft.close();
    this.#editDraft.close();
  }

  async #drain() {
    if (this.#sending) return;
    this.#sending = true;
    try {
      for (;;) {
        const item = this.#state.outbox[0];
        if (!item || item.refused !== null || this.#life.signal.aborted) return;
        const message = await this.#deliver(item);
        if (this.#life.signal.aborted || !message) return;
        this.#set({
          ...this.#state,
          messages: merged(this.#state.messages, [message]),
          outbox: this.#state.outbox.filter(({ requestId }) => requestId !== item.requestId),
        });
      }
    } finally {
      this.#sending = false;
    }
  }

  /** @returns `null` when it was refused or stopped. */
  async #deliver(item: Outgoing) {
    const signal = this.#life.signal;
    for (let failures = 1; !signal.aborted; failures++) {
      try {
        return await this.#api.sendMessage(
          this.#id,
          item.requestId,
          item.text,
          this.#thread,
          signal,
          item.attachments.map(({ id }) => id),
        );
      } catch (error) {
        if (signal.aborted) return null;
        if (!(error instanceof ApiError)) throw error;
        if (!passing(error)) {
          this.#changeOutbox(item.requestId, (it) => ({ ...it, refused: error.type }));
          return null;
        }
        await pause(Math.max(waitAfter(failures, this.#random), error.retryAfter), signal);
      }
    }
    return null;
  }

  #changeOutbox(requestId: string, change: (item: Outgoing) => Outgoing) {
    this.#set({
      ...this.#state,
      outbox: this.#state.outbox.map((item) =>
        item.requestId === requestId ? change(item) : item,
      ),
    });
  }

  #set(state: TimelineState) {
    if (this.#life.signal.aborted) return;
    this.#state = state;
    this.#changed(state);
  }
}

/** By sequence; a newer state of a message replaces the older one. */
function merged(known: readonly ChatMessage[], fresh: readonly ChatMessage[]): ChatMessage[] {
  const byId = new Map(known.map((message) => [message.id, message]));
  for (const message of fresh) {
    const old = byId.get(message.id);
    if (!old || old.changedIn <= message.changedIn) byId.set(message.id, message);
  }
  return [...byId.values()].sort((a, b) => a.sequence - b.sequence);
}
