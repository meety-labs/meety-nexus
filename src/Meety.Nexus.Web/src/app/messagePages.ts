import type { ChatMessage, MessagePage } from '../protocol';

/** Changes of this view, from where it was. */
export interface ViewChanges {
  messages: readonly ChatMessage[];
  position: string;
}

/**
 * What one view knows of the messages of a conversation or a thread: the rows it shows, how far back
 * they reach without a gap, and the position of the changes it has taken in. It decides which answers
 * still fit; it asks nobody itself.
 *
 * - The history goes back from `oldest`, the oldest row of the pages read so far. A change to an
 *   older message does not move it: it waits until the page with that message arrives.
 * - Every answer belongs to a generation. `reset` begins a new one, after a clear, a removal or when
 *   the server says so: answers to requests of before are dropped, also late ones.
 * - Nothing up to `floor`, the last message cleared away for the user, is shown.
 */
export class MessagePages {
  #rows: readonly ChatMessage[] = [];
  #oldest: number | null = null;
  #older = false;
  #position: string | null = null;
  #floor = 0;
  #generation = 0;
  /** Changes to messages older than `oldest`, for the page that brings them. */
  #ahead = new Map<string, ChatMessage>();

  /** Oldest first. */
  get rows() {
    return this.#rows;
  }

  /** There are older messages that the user may read. */
  get older() {
    return this.#older;
  }

  /** The sequence to read older messages before; `null` before the first page. */
  get oldest() {
    return this.#oldest;
  }

  /** Of the changes taken in; `null` until the first page: then the newest page is read. */
  get position() {
    return this.#position;
  }

  /** Give it to a request, and its answer back. */
  get generation() {
    return this.#generation;
  }

  /**
   * Begins again: the next read is the newest page, and answers to earlier requests are dropped.
   * @param floor Messages up to it are cleared away for the user; it only grows.
   */
  reset(floor = this.#floor) {
    this.#generation++;
    this.#position = null;
    this.#floor = Math.max(this.#floor, floor);
    this.#rows = this.#rows.filter(({ sequence }) => sequence > this.#floor);
    this.#ahead.clear();
  }

  /** The newest page, in place of everything before. @returns whether it was taken in. */
  newest(page: MessagePage, generation: number) {
    if (generation !== this.#generation) return false;
    this.#rows = this.#visible(page.messages);
    this.#oldest = lowest(page.messages);
    this.#older = !page.complete && page.messages.length > 0;
    this.#position = page.position;
    this.#ahead.clear();
    return true;
  }

  /** Changes after `position`: new rows, and newer states of rows. @returns whether it was taken in. */
  changes(page: ViewChanges, generation: number) {
    if (generation !== this.#generation) return false;
    const loaded = new Set(this.#rows.map(({ id }) => id));
    const now: ChatMessage[] = [];
    for (const message of page.messages) {
      if (loaded.has(message.id) || this.#oldest === null || message.sequence >= this.#oldest) {
        now.push(message);
      } else if ((this.#ahead.get(message.id)?.changedIn ?? -1) < message.changedIn) {
        this.#ahead.set(message.id, message);
      }
    }
    this.#rows = merged(this.#rows, this.#visible(now));
    this.#position = page.position;
    return true;
  }

  /** The page before `before`. @returns whether it was taken in: only if it still continues the history. */
  olderPage(page: MessagePage, generation: number, before: number) {
    if (generation !== this.#generation || before !== this.#oldest) return false;
    const rows = page.messages.map((message) => {
      const later = this.#ahead.get(message.id);
      this.#ahead.delete(message.id);
      return later && later.changedIn > message.changedIn ? later : message;
    });
    this.#rows = merged(this.#rows, this.#visible(rows));
    this.#oldest = lowest(page.messages) ?? this.#oldest;
    this.#older = !page.complete;
    return true;
  }

  /** A message that the user has changed: only if it is shown. */
  update(message: ChatMessage) {
    if (this.#rows.some(({ id }) => id === message.id)) {
      this.#rows = merged(this.#rows, [message]);
    }
  }

  /** A message that the user has sent. */
  add(message: ChatMessage) {
    this.#rows = merged(this.#rows, this.#visible([message]));
  }

  #visible(messages: readonly ChatMessage[]) {
    return messages.filter(({ sequence }) => sequence > this.#floor);
  }
}

const lowest = (messages: readonly ChatMessage[]) =>
  messages.length === 0 ? null : Math.min(...messages.map(({ sequence }) => sequence));

/** By sequence; a newer state of a message replaces the older one. */
function merged(known: readonly ChatMessage[], fresh: readonly ChatMessage[]): ChatMessage[] {
  const byId = new Map(known.map((message) => [message.id, message]));
  for (const message of fresh) {
    const old = byId.get(message.id);
    if (!old || old.changedIn <= message.changedIn) byId.set(message.id, message);
  }
  return [...byId.values()].sort((a, b) => a.sequence - b.sequence);
}
