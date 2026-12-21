import {
  ApiError,
  waitAfter,
  type Api,
  type ChatMessage,
  type ConversationDetails,
  type ConversationSummary,
  type Typing,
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
}

export interface ThreadState extends TimelineState {
  /** The message of the conversation that the thread answers. */
  root: string;
}

/** The conversation on the screen. */
export interface ChatState extends TimelineState {
  id: string;
  /** `null` until the first answer. */
  details: ConversationDetails | null;
  /** The thread beside it, if one is open. */
  thread: ThreadState | null;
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

const emptyTimeline: TimelineState = {
  messages: [],
  loaded: false,
  older: false,
  outbox: [],
  gone: false,
  typing: [],
};

/** How long a notice of typing counts; members repeat it while they type. */
export const typingShown = 6_000;
/** How long after a message a notice of typing from its writer is taken as late. */
const typingLate = 2_000;
/** How often the own typing is told. */
export const typingTold = 3_000;

/** Statuses after which another attempt may succeed. */
const passing = (error: ApiError) =>
  error.status === 0 || error.status === 408 || error.status === 429 || error.status >= 500;

/**
 * The messages of the conversation, or of one thread: fetched, caught up with the changes since the
 * version on the screen, and sent in order from an outbox.
 */
class Timeline {
  readonly #api: Api;
  readonly #random: () => number;
  readonly #id: string;
  readonly #thread: string | null;
  readonly #changed: (state: TimelineState) => void;
  /** Messages not shown before; `first` for the first page. */
  readonly #heard: (messages: readonly ChatMessage[], first: boolean) => void;
  readonly #life = new AbortController();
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
  ) {
    this.#api = api;
    this.#random = random;
    this.#id = id;
    this.#thread = thread;
    this.#changed = changed;
    this.#heard = heard;
    this.#state = emptyTimeline;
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

  send(text: string) {
    const outgoing: Outgoing = { requestId: crypto.randomUUID(), text, refused: null };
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

/** The conversations of the user. The server says only that something has changed: then the list,
 * the conversation on the screen and its open thread are fetched again. */
export class Conversations {
  readonly #api: Api;
  readonly #platform: Platform;
  readonly #random: () => number;
  readonly #changed: (state: ConversationsState) => void;
  readonly #now: () => number;
  /** The own user, `null` while unknown. */
  readonly #me: () => string | null;
  /** A message of somebody else has come that is not on a visible screen. */
  readonly #incoming: () => void;
  #state = noConversations;
  /** From the event stream: `null` without a connection. */
  #news: number | null = null;
  #watchers = 0;
  #listFetched: number | null = null;
  #listLoading = new AbortController();
  #next: string | null = null;
  #openFetched: number | null = null;
  #chat: Timeline | null = null;
  #thread: Timeline | null = null;
  #details: ConversationDetails | null = null;
  #reading = false;
  /** Who types where, until when: by conversation and thread (`''` for the conversation). */
  #typing = new Map<string, Map<string, number>>();
  #typingTimer: ReturnType<typeof setTimeout> | undefined;
  /** Until when notices of typing are late: by conversation, thread and writer. */
  #written = new Map<string, number>();

  constructor(
    api: Api,
    platform: Platform,
    random: () => number,
    changed: (state: ConversationsState) => void,
    {
      now = () => performance.now(),
      me = () => null,
      incoming = () => undefined,
    }: { now?: () => number; me?: () => string | null; incoming?: () => void } = {},
  ) {
    this.#api = api;
    this.#platform = platform;
    this.#random = random;
    this.#changed = changed;
    this.#now = now;
    this.#me = me;
    this.#incoming = incoming;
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
    this.#closeChat();
    this.#listFetched = null;
    this.#next = null;
    this.#set(noConversations);
  }

  /** Shows one conversation. @returns what closes it; unsent messages are given up. */
  open(id: string) {
    this.#closeChat();
    const chat = new Timeline(
      this.#api,
      this.#random,
      id,
      null,
      () => this.#show(),
      (news, first) => this.#wrote(chat, news, first),
    );
    this.#chat = chat;
    this.#details = null;
    this.#show();
    this.#look();
    const forget = this.#platform.onVisible(() => void this.#markRead());
    return () => {
      forget();
      if (this.#chat === chat) {
        this.#closeChat();
        this.#set({ ...this.#state, open: null });
      }
    };
  }

  /** Shows the thread of a message of the open conversation beside it. @returns what closes it. */
  openThread(root: string) {
    const chat = this.#chat;
    if (!chat) return () => undefined;
    this.#thread?.close();
    const thread = new Timeline(
      this.#api,
      this.#random,
      chat.id,
      root,
      () => this.#show(),
      (news, first) => {
        this.#wrote(thread, news, first);
        const others = news.some(({ author }) => this.#fromOthers(author));
        if (!first && others && !this.#platform.isVisible()) this.#incoming();
      },
    );
    this.#thread = thread;
    this.#show();
    void thread.fetch();
    return () => {
      if (this.#thread === thread) {
        thread.close();
        this.#thread = null;
        this.#show();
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

  /** Older messages of the open conversation, or of its thread. */
  older(inThread = false) {
    return (inThread ? this.#thread : this.#chat)?.older() ?? Promise.resolve();
  }

  /** Sends in order, and again after a failure, with the same request ID: nothing is sent twice. */
  send(text: string, inThread = false) {
    (inThread ? this.#thread : this.#chat)?.send(text);
  }

  /** After a refusal. */
  resend(requestId: string, inThread = false) {
    (inThread ? this.#thread : this.#chat)?.resend(requestId);
  }

  discard(requestId: string, inThread = false) {
    (inThread ? this.#thread : this.#chat)?.discard(requestId);
  }

  /** The own user types in the conversation or its thread. */
  typed(inThread = false) {
    (inThread ? this.#thread : this.#chat)?.typed(this.#now());
  }

  async edit(messageId: string, text: string) {
    const open = this.#state.open;
    if (!open) return;
    const message = await this.#api.editMessage(open.id, messageId, text);
    this.#chat?.show(message);
    this.#thread?.show(message);
  }

  /** Puts an emoji on a message of the open conversation or thread, or takes it away. */
  async react(messageId: string, emoji: string, on: boolean) {
    const open = this.#state.open;
    if (!open) return;
    const message = await this.#api.react(open.id, messageId, emoji, on);
    this.#chat?.show(message);
    this.#thread?.show(message);
  }

  async delete(messageId: string) {
    const open = this.#state.open;
    if (!open) return;
    await this.#api.deleteMessage(open.id, messageId);
    this.refresh();
  }

  /** From the event stream. */
  typing({ conversation, user, thread }: Typing) {
    const key = `${conversation}|${thread ?? ''}`;
    // A notice can come just after the message it was for.
    if ((this.#written.get(`${key}|${user}`) ?? -Infinity) > this.#now()) return;
    const users = this.#typing.get(key) ?? new Map<string, number>();
    users.set(user, this.#now() + typingShown);
    this.#typing.set(key, users);
    this.#showTyping();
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
    const chat = this.#chat;
    if (chat && news !== this.#openFetched) {
      this.#openFetched = news;
      const { id } = chat;
      void chat
        .fetch(async (signal) => {
          const details = await this.#api.conversation(id, signal);
          if (!signal.aborted && this.#chat === chat) {
            this.#details = details;
          }
        })
        .then(() => this.#markRead());
      void this.#thread?.fetch();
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
      this.#hear(list);
      this.#set({ ...this.#state, list, more: this.#next !== null, unread: unreadIn(list) });
    });
  }

  /** What somebody has seen on the screen counts as read, on all devices of the user. */
  async #markRead() {
    const chat = this.#chat;
    if (this.#reading || !chat) return;
    this.#reading = true;
    try {
      await untilVisible(this.#platform, chat.signal);
      const last = chat.state.messages.at(-1)?.sequence ?? 0;
      const details = this.#details;
      if (this.#chat !== chat || !details || last <= details.readUpTo) return;
      await this.#api.markRead(chat.id, last);
      if (this.#chat !== chat) return;
      this.#details = { ...details, readUpTo: Math.max(details.readUpTo, last) };
      const list = this.#state.list?.map((item) =>
        item.id === chat.id
          ? { ...item, unread: 0, readUpTo: Math.max(item.readUpTo, last) }
          : item,
      );
      if (list) this.#state = { ...this.#state, list, unread: unreadIn(list) };
      this.#show();
    } catch {
      // The next change tries again.
    } finally {
      this.#reading = false;
    }
  }

  /** Compared with the list before: the newest messages of others that have come since. Not on
   * the first list, and not for the conversation on a visible screen. */
  #hear(list: readonly ConversationSummary[]) {
    const before = this.#state.list;
    if (!before) return;
    const known = new Map(before.map(({ id, last }) => [id, last?.sequence ?? 0]));
    const looking = this.#platform.isVisible() ? this.#chat?.id : undefined;
    const heard = list.some(
      ({ id, last, readUpTo }) =>
        !!last &&
        !last.deletedAt &&
        last.sequence > (known.get(id) ?? 0) &&
        last.sequence > readUpTo &&
        this.#fromOthers(last.author) &&
        id !== looking,
    );
    if (heard) this.#incoming();
  }

  #fromOthers(author: { id: string } | null) {
    const me = this.#me();
    return !!author && me !== null && author.id !== me;
  }

  /** Whoever has written has stopped typing. On the first page: whoever wrote last;
   * somebody who types on tells it again soon. */
  #wrote(timeline: Timeline, messages: readonly ChatMessage[], first: boolean) {
    const key = `${timeline.id}|${timeline.thread ?? ''}`;
    const until = this.#now() + typingLate;
    for (const { author } of first ? messages.slice(-1) : messages) {
      if (!author) continue;
      this.#typing.get(key)?.delete(author.id);
      if (!first) this.#written.set(`${key}|${author.id}`, until);
    }
    for (const [writer, quiet] of this.#written) {
      if (quiet <= this.#now()) this.#written.delete(writer);
    }
    this.#showTyping();
  }

  #showTyping() {
    clearTimeout(this.#typingTimer);
    const now = this.#now();
    let next = Infinity;
    for (const [key, users] of this.#typing) {
      for (const [user, until] of users) {
        if (until <= now) users.delete(user);
        else next = Math.min(next, until);
      }
      if (users.size === 0) this.#typing.delete(key);
    }
    const here = (timeline: Timeline) => [
      ...(this.#typing.get(`${timeline.id}|${timeline.thread ?? ''}`)?.keys() ?? []),
    ];
    if (this.#chat) this.#chat.showTyping(here(this.#chat));
    if (this.#thread) this.#thread.showTyping(here(this.#thread));
    if (next !== Infinity) {
      this.#typingTimer = setTimeout(() => this.#showTyping(), next - now);
    }
  }

  #closeChat() {
    this.#chat?.close();
    this.#thread?.close();
    this.#chat = this.#thread = null;
    this.#details = null;
    this.#openFetched = null;
    clearTimeout(this.#typingTimer);
    this.#typing.clear();
    this.#written.clear();
  }

  /** The open conversation as its timelines have it now. */
  #show() {
    const chat = this.#chat;
    if (!chat) return;
    const thread = this.#thread;
    this.#set({
      ...this.#state,
      open: {
        ...chat.state,
        id: chat.id,
        details: this.#details,
        thread: thread ? { ...thread.state, root: thread.thread ?? '' } : null,
      },
    });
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
