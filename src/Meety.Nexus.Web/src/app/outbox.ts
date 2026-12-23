import { ApiError, waitAfter, type Api, type Attachment, type ChatMessage } from '../protocol';
import { pause } from './work';

/** A message that the server has not confirmed yet. */
export interface Outgoing {
  requestId: string;
  text: string;
  /** Uploaded already. */
  attachments: readonly Attachment[];
  /** The problem type of a refusal. It waits for `resend` or `discard`; the ones after it wait, too. */
  refused: string | null;
}

/** Statuses after which another attempt may succeed. */
const passing = (error: ApiError) =>
  error.status === 0 || error.status === 408 || error.status === 429 || error.status >= 500;

/** Whoever shows an outbox: the conversation or thread on the screen. */
export interface OutboxWatcher {
  /** The items have changed. */
  changed(): void;
  /** The server has the message; it is no longer among the items. */
  delivered(message: ChatMessage): void;
}

/**
 * Messages on their way to one conversation or thread, sent one after another in the order in which
 * they were written. After a failure the same request ID is sent again, so nothing arrives twice; a
 * refusal stops the queue until the user resends or discards that message. It goes on sending while
 * nobody shows it.
 */
export class Outbox {
  readonly #api: Api;
  readonly #random: () => number;
  readonly #id: string;
  readonly #thread: string | null;
  readonly #signal: AbortSignal;
  readonly #watchers = new Set<OutboxWatcher>();
  #items: readonly Outgoing[] = [];
  #sending = false;

  /** @param signal Ends the sending; what is left is given up. */
  constructor(
    api: Api,
    random: () => number,
    id: string,
    thread: string | null,
    signal: AbortSignal,
  ) {
    this.#api = api;
    this.#random = random;
    this.#id = id;
    this.#thread = thread;
    this.#signal = signal;
  }

  /** In the order in which they are sent. */
  get items() {
    return this.#items;
  }

  /** Nothing to send and nobody who shows it: it can go. */
  get idle() {
    return (this.#items.length === 0 && this.#watchers.size === 0) || this.#signal.aborted;
  }

  /** @returns what ends the watching; the sending goes on. */
  watch(watcher: OutboxWatcher) {
    this.#watchers.add(watcher);
    return () => void this.#watchers.delete(watcher);
  }

  add(text: string, attachments: readonly Attachment[]) {
    this.#set([
      ...this.#items,
      { requestId: crypto.randomUUID(), text, attachments, refused: null },
    ]);
    void this.#drain();
  }

  resend(requestId: string) {
    this.#change(requestId, (item) => ({ ...item, refused: null }));
    void this.#drain();
  }

  discard(requestId: string) {
    this.#set(this.#items.filter((item) => item.requestId !== requestId));
    void this.#drain();
  }

  /** The conversation is gone: nothing can be sent there any more. */
  clear() {
    this.#set([]);
  }

  async #drain() {
    if (this.#sending) return;
    this.#sending = true;
    try {
      for (;;) {
        const item = this.#items[0];
        if (!item || item.refused !== null || this.#signal.aborted) return;
        const message = await this.#deliver(item);
        if (this.#signal.aborted || !message) return;
        this.#items = this.#items.filter(({ requestId }) => requestId !== item.requestId);
        this.#watchers.forEach((watcher) => watcher.delivered(message));
      }
    } finally {
      this.#sending = false;
    }
  }

  /** @returns `null` when it was refused or stopped. */
  async #deliver(item: Outgoing) {
    const signal = this.#signal;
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
          this.#change(item.requestId, (it) => ({ ...it, refused: error.type }));
          return null;
        }
        await pause(Math.max(waitAfter(failures, this.#random), error.retryAfter), signal);
      }
    }
    return null;
  }

  #change(requestId: string, change: (item: Outgoing) => Outgoing) {
    this.#set(this.#items.map((item) => (item.requestId === requestId ? change(item) : item)));
  }

  #set(items: readonly Outgoing[]) {
    if (this.#signal.aborted) return;
    this.#items = items;
    this.#watchers.forEach((watcher) => watcher.changed());
  }
}

/** The outboxes of the signed-in user, one for each conversation and thread: switching conversations
 * neither stops nor repeats a message. Only in memory. */
export class Outboxes {
  readonly #api: Api;
  readonly #random: () => number;
  readonly #all = new Map<string, Outbox>();
  #life = new AbortController();

  constructor(api: Api, random: () => number) {
    this.#api = api;
    this.#random = random;
  }

  of(id: string, thread: string | null) {
    for (const [key, outbox] of this.#all) if (outbox.idle) this.#all.delete(key);
    const key = `${id}/${thread ?? ''}`;
    let outbox = this.#all.get(key);
    if (!outbox) {
      outbox = new Outbox(this.#api, this.#random, id, thread, this.#life.signal);
      this.#all.set(key, outbox);
    }
    return outbox;
  }

  /** For another user, or after signing out: what is not sent yet is given up. */
  forget() {
    this.#life.abort();
    this.#life = new AbortController();
    this.#all.clear();
  }
}
