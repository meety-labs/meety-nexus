import type { Api, ConversationSummary } from '../protocol';
import { OneAtATime, repeat } from './work';

export interface ListState {
  /** The most recently active first. `null` until it is known. */
  list: readonly ConversationSummary[] | null;
  /** There are more in the list. */
  more: boolean;
  /** Unread messages in the conversations of the list. */
  unread: number;
}

export const noList: ListState = { list: null, more: false, unread: 0 };

/**
 * The list of the conversations of the user, as deep as it has been loaded. Read again, it is read from the first page
 * down to the same depth, and nothing of the earlier list stays: a conversation that has moved, gone or changed
 * elsewhere is shown as the server has it now. One read at a time; asked again while it reads, it reads once more.
 */
export class ConversationList {
  readonly #api: Api;
  readonly #random: () => number;
  readonly #changed: (state: ListState, before?: readonly ConversationSummary[] | null) => void;
  readonly #reading = new OneAtATime(() => this.#read());
  #state = noList;
  #next: string | null = null;
  /** Raised by every read and by `forget`: an answer to an earlier one is dropped. */
  #generation = 0;
  #life = new AbortController();

  /** @param changed With `before`, the list before, after it was read again (`null` the first time). */
  constructor(
    api: Api,
    random: () => number,
    changed: (state: ListState, before?: readonly ConversationSummary[] | null) => void,
  ) {
    this.#api = api;
    this.#random = random;
    this.#changed = changed;
  }

  get state() {
    return this.#state;
  }

  refresh() {
    return this.#reading.run();
  }

  /** The next part of the list. */
  async more() {
    const after = this.#next;
    if (!after) return;
    const generation = this.#generation;
    const page = await this.#api.conversations(after, this.#life.signal);
    if (generation !== this.#generation || this.#next !== after) return;
    this.#next = page.next;
    this.#set([
      ...(this.#state.list ?? []),
      ...unknown(this.#state.list ?? [], page.conversations),
    ]);
  }

  /** The own user has read the conversation up to `upTo`. */
  read(id: string, upTo: number) {
    const list = this.#state.list;
    if (!list) return;
    this.#set(
      list.map((item) =>
        item.id === id ? { ...item, unread: 0, readUpTo: Math.max(item.readUpTo, upTo) } : item,
      ),
    );
  }

  /** For another user. */
  forget() {
    this.#life.abort();
    this.#life = new AbortController();
    this.#generation++;
    this.#next = null;
    this.#state = noList;
  }

  async #read() {
    const signal = this.#life.signal;
    await repeat(signal, this.#random, async () => {
      const generation = ++this.#generation;
      const before = this.#state.list;
      const depth = before?.length ?? 0;
      let page = await this.#api.conversations(null, signal);
      let list = page.conversations;
      while (page.next && list.length < depth && !signal.aborted) {
        page = await this.#api.conversations(page.next, signal);
        list = [...list, ...unknown(list, page.conversations)];
      }
      if (generation !== this.#generation) return;
      this.#next = page.next;
      this.#set(list, before);
    });
  }

  #set(list: readonly ConversationSummary[], before?: readonly ConversationSummary[] | null) {
    this.#state = { list, more: this.#next !== null, unread: unreadIn(list) };
    this.#changed(this.#state, before);
  }
}

/** A conversation that has moved meanwhile could come twice. */
const unknown = (list: readonly ConversationSummary[], page: readonly ConversationSummary[]) => {
  const known = new Set(list.map(({ id }) => id));
  return page.filter(({ id }) => !known.has(id));
};

const unreadIn = (list: readonly ConversationSummary[]) =>
  list.reduce((sum, { unread }) => sum + unread, 0);
