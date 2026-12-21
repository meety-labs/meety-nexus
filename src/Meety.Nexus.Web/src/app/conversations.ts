import {
  ApiError,
  waitAfter,
  type Api,
  type ChatMessage,
  type ConversationDetails,
  type ConversationSummary,
} from '../protocol';
import type { Platform } from './platform';
import { pause, repeat, untilVisible } from './work';

/** A message that the server has not confirmed yet. */
export interface Outgoing {
  requestId: string;
  text: string;
  /** The problem type of a refusal. It waits for `resend` or `discard`; the ones after it wait, too. */
  refused: string | null;
}

/** The conversation on the screen. */
export interface ChatState {
  id: string;
  /** `null` until the first answer. */
  details: ConversationDetails | null;
  /** Oldest first, also deleted ones, which have no text. */
  messages: readonly ChatMessage[];
  loaded: boolean;
  /** There are older messages that the user may read. */
  older: boolean;
  /** In the order in which they are sent. */
  outbox: readonly Outgoing[];
  /** It does not exist, or the user is no member (any more). */
  gone: boolean;
}

export interface ConversationsState {
  /** The most recently active first. `null` until it is known. */
  list: readonly ConversationSummary[] | null;
  /** There are more in the list. */
  more: boolean;
  /** Unread messages in the conversations of the list. */
  unread: number;
  open: ChatState | null;
}

export const noConversations: ConversationsState = {
  list: null,
  more: false,
  unread: 0,
  open: null,
};

/** Statuses after which another attempt may succeed. */
const passing = (error: ApiError) =>
  error.status === 0 || error.status === 408 || error.status === 429 || error.status >= 500;

/** The conversations of the user. The server says only that something has changed: then the list and
 * the conversation on the screen are fetched again. */
export class Conversations {
  readonly #api: Api;
  readonly #platform: Platform;
  readonly #random: () => number;
  readonly #changed: (state: ConversationsState) => void;
  #state = noConversations;
  /** From the event stream: `null` without a connection. */
  #news: number | null = null;
  #watchers = 0;
  #listFetched: number | null = null;
  #listLoading = new AbortController();
  #next: string | null = null;
  #openFetched: number | null = null;
  #openLoading = new AbortController();
  /** Ends with the conversation on the screen. */
  #openLife = new AbortController();
  /** Of the messages on the screen: the changes since it are fetched. */
  #version: number | null = null;
  #sending = false;
  #reading = false;

  constructor(
    api: Api,
    platform: Platform,
    random: () => number,
    changed: (state: ConversationsState) => void,
  ) {
    this.#api = api;
    this.#platform = platform;
    this.#random = random;
    this.#changed = changed;
  }

  /** The list is on the screen. @returns what ends the watching. */
  watch() {
    this.#watchers++;
    this.#look();
    return () => {
      this.#watchers--;
      this.#look();
    };
  }

  /** @param news `null` without a connection. What is known stays. */
  follow(news: number | null) {
    this.#news = news;
    this.#look();
  }

  /** For another user. */
  forget() {
    this.#listLoading.abort();
    this.#openLoading.abort();
    this.#openLife.abort();
    this.#listFetched = this.#openFetched = this.#version = null;
    this.#next = null;
    this.#set(noConversations);
  }

  /** Shows one conversation. @returns what closes it; unsent messages are given up. */
  open(id: string) {
    this.#openLoading.abort();
    this.#openLife.abort();
    this.#openLife = new AbortController();
    const life = this.#openLife;
    this.#openFetched = this.#version = null;
    this.#set({
      ...this.#state,
      open: {
        id,
        details: null,
        messages: [],
        loaded: false,
        older: false,
        outbox: [],
        gone: false,
      },
    });
    this.#look();
    const forget = this.#platform.onVisible(() => this.#markRead());
    return () => {
      forget();
      if (this.#openLife === life) {
        life.abort();
        this.#openLoading.abort();
        this.#openFetched = this.#version = null;
        this.#set({ ...this.#state, open: null });
      }
    };
  }

  /** The next part of the list. */
  async more() {
    const after = this.#next;
    if (!after) return;
    const { signal } = this.#listLoading;
    const page = await this.#api.conversations(after, signal);
    if (signal.aborted || this.#next !== after) return;
    this.#next = page.next;
    const known = new Set(this.#state.list?.map(({ id }) => id));
    const list = [
      ...(this.#state.list ?? []),
      ...page.conversations.filter(({ id }) => !known.has(id)),
    ];
    this.#set({ ...this.#state, list, more: page.next !== null, unread: unreadIn(list) });
  }

  /** Older messages of the open conversation. */
  async older() {
    const open = this.#state.open;
    const first = open?.messages[0];
    if (!open || !first || !open.older) return;
    const signal = this.#openLife.signal;
    const page = await this.#api.messages(open.id, { before: first.sequence }, signal);
    this.#changeOpen(open.id, (chat) => ({
      ...chat,
      messages: merged(chat.messages, page.messages),
      older: !page.complete,
    }));
  }

  /** Sends in order, and again after a failure, with the same request ID: nothing is sent twice. */
  send(text: string) {
    const open = this.#state.open;
    if (!open) return;
    const outgoing: Outgoing = { requestId: crypto.randomUUID(), text, refused: null };
    this.#changeOpen(open.id, (chat) => ({ ...chat, outbox: [...chat.outbox, outgoing] }));
    void this.#drain();
  }

  /** After a refusal. */
  resend(requestId: string) {
    this.#changeOutbox(requestId, (item) => ({ ...item, refused: null }));
    void this.#drain();
  }

  discard(requestId: string) {
    const open = this.#state.open;
    if (!open) return;
    this.#changeOpen(open.id, (chat) => ({
      ...chat,
      outbox: chat.outbox.filter((item) => item.requestId !== requestId),
    }));
    void this.#drain();
  }

  async edit(messageId: string, text: string) {
    const open = this.#state.open;
    if (!open) return;
    const message = await this.#api.editMessage(open.id, messageId, text);
    this.#changeOpen(open.id, (chat) => ({ ...chat, messages: merged(chat.messages, [message]) }));
  }

  async delete(messageId: string) {
    const open = this.#state.open;
    if (!open) return;
    await this.#api.deleteMessage(open.id, messageId);
    this.#changeOpen(open.id, (chat) => ({
      ...chat,
      messages: chat.messages.map((message) =>
        message.id === messageId
          ? { ...message, text: null, deletedAt: new Date().toISOString() }
          : message,
      ),
    }));
  }

  /** What the user has changed is fetched at once; the event stream would say it, too. */
  refresh() {
    this.#listFetched = this.#openFetched = null;
    this.#look();
  }

  #look() {
    const news = this.#news;
    if (news === null) return;
    if (this.#watchers > 0 && news !== this.#listFetched) {
      this.#listFetched = news;
      void this.#fetchList();
    }
    if (this.#state.open && news !== this.#openFetched) {
      this.#openFetched = news;
      void this.#fetchOpen(this.#state.open.id);
    }
  }

  async #fetchList() {
    this.#listLoading.abort();
    const { signal } = (this.#listLoading = new AbortController());
    await repeat(signal, this.#random, async () => {
      const page = await this.#api.conversations(null, signal);
      if (signal.aborted) return;
      // Conversations beyond the first page stay until the list is opened again.
      const fresh = new Set(page.conversations.map(({ id }) => id));
      const last = page.conversations.at(-1);
      const kept =
        page.next && last
          ? (this.#state.list ?? []).filter(
              (item) => !fresh.has(item.id) && item.activeAt < last.activeAt,
            )
          : [];
      if (kept.length === 0) this.#next = page.next;
      const list = [...page.conversations, ...kept];
      this.#set({ ...this.#state, list, more: this.#next !== null, unread: unreadIn(list) });
    });
  }

  async #fetchOpen(id: string) {
    this.#openLoading.abort();
    const { signal } = (this.#openLoading = new AbortController());
    await repeat(signal, this.#random, async () => {
      try {
        const details = await this.#api.conversation(id, signal);
        const since = this.#version;
        let page = await this.#api.messages(id, since === null ? {} : { since }, signal);
        // Too many changes: the newest page again, without the older ones.
        const fresh = since === null || !page.complete;
        if (since !== null && !page.complete) {
          page = await this.#api.messages(id, {}, signal);
        }
        if (signal.aborted) return;
        this.#version = page.version;
        this.#changeOpen(id, (chat) => ({
          ...chat,
          details,
          messages: fresh ? page.messages : merged(chat.messages, page.messages),
          older: fresh ? !page.complete && page.messages.length > 0 : chat.older,
          loaded: true,
          gone: false,
        }));
        void this.#markRead();
      } catch (error) {
        if (error instanceof ApiError && error.status === 404 && !signal.aborted) {
          this.#changeOpen(id, (chat) => ({ ...chat, loaded: true, gone: true, outbox: [] }));
        }
        throw error;
      }
    });
  }

  async #drain() {
    if (this.#sending) return;
    this.#sending = true;
    try {
      for (;;) {
        const open = this.#state.open;
        const item = open?.outbox[0];
        if (!open || !item || item.refused !== null) return;
        const signal = this.#openLife.signal;
        const message = await this.#deliver(open.id, item, signal);
        if (signal.aborted || !message) return;
        this.#changeOpen(open.id, (chat) => ({
          ...chat,
          messages: merged(chat.messages, [message]),
          outbox: chat.outbox.filter(({ requestId }) => requestId !== item.requestId),
        }));
      }
    } finally {
      this.#sending = false;
    }
  }

  /** @returns `null` when it was refused or stopped. */
  async #deliver(id: string, item: Outgoing, signal: AbortSignal) {
    for (let failures = 1; !signal.aborted; failures++) {
      try {
        return await this.#api.sendMessage(id, item.requestId, item.text, signal);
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

  /** What somebody has seen on the screen counts as read, on all devices of the user. */
  async #markRead() {
    if (this.#reading) return;
    this.#reading = true;
    try {
      const signal = this.#openLife.signal;
      await untilVisible(this.#platform, signal);
      const open = this.#state.open;
      const last = open?.messages.at(-1)?.sequence ?? 0;
      if (signal.aborted || !open?.details || last <= open.details.readUpTo) return;
      await this.#api.markRead(open.id, last);
      this.#changeOpen(open.id, (chat) =>
        chat.details ? { ...chat, details: { ...chat.details, readUpTo: last } } : chat,
      );
      const list = this.#state.list?.map((item) =>
        item.id === open.id
          ? { ...item, unread: 0, readUpTo: Math.max(item.readUpTo, last) }
          : item,
      );
      if (list) this.#set({ ...this.#state, list, unread: unreadIn(list) });
    } catch {
      // The next change tries again.
    } finally {
      this.#reading = false;
    }
  }

  #changeOutbox(requestId: string, change: (item: Outgoing) => Outgoing) {
    const open = this.#state.open;
    if (!open) return;
    this.#changeOpen(open.id, (chat) => ({
      ...chat,
      outbox: chat.outbox.map((item) => (item.requestId === requestId ? change(item) : item)),
    }));
  }

  #changeOpen(id: string, change: (chat: ChatState) => ChatState) {
    const open = this.#state.open;
    if (open?.id === id) {
      this.#set({ ...this.#state, open: change(open) });
    }
  }

  #set(state: ConversationsState) {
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

const unreadIn = (list: readonly ConversationSummary[]) =>
  list.reduce((sum, { unread }) => sum + unread, 0);
