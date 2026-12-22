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

/**
 * Messages on their way to one conversation or thread, sent one after another in the order in which
 * they were written. After a failure the same request ID is sent again, so nothing arrives twice; a
 * refusal stops the queue until the user resends or discards that message.
 */
export class Outbox {
  readonly #api: Api;
  readonly #random: () => number;
  readonly #id: string;
  readonly #thread: string | null;
  readonly #signal: AbortSignal;
  readonly #changed: () => void;
  readonly #delivered: (message: ChatMessage) => void;
  #items: readonly Outgoing[] = [];
  #sending = false;

  /**
   * @param signal Ends the sending; what is left is given up.
   * @param changed The items have changed.
   * @param delivered The server has the message; it is no longer among the items.
   */
  constructor(
    api: Api,
    random: () => number,
    id: string,
    thread: string | null,
    signal: AbortSignal,
    changed: () => void,
    delivered: (message: ChatMessage) => void,
  ) {
    this.#api = api;
    this.#random = random;
    this.#id = id;
    this.#thread = thread;
    this.#signal = signal;
    this.#changed = changed;
    this.#delivered = delivered;
  }

  /** In the order in which they are sent. */
  get items() {
    return this.#items;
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
        this.#delivered(message);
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
    this.#changed();
  }
}
