import type {
  Api,
  AttachmentLimits,
  ChatMessage,
  ConversationDetails,
  ConversationSummary,
  Typing,
} from '../protocol';
import type { Platform } from './platform';
import { Timeline, type TimelineState } from './timeline';
import { placeOf, TypingBoard } from './typing';
import { repeat, untilVisible } from './work';

export type { Outgoing, TimelineState } from './timeline';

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
  /** Asked to mark as read while it was marking: once more afterwards. */
  #readAgain = false;
  readonly #typing: TypingBoard;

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
    this.#typing = new TypingBoard(now, () => this.#showTyping());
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
      this.#platform.thumbnail,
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
      this.#platform.thumbnail,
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
    return this.#timeline(inThread)?.older() ?? Promise.resolve();
  }

  /** Sends in order, and again after a failure, with the same request ID: nothing is sent twice. */
  send(text: string, inThread = false) {
    this.#timeline(inThread)?.send(text);
  }

  /** Files for the next message in the conversation or its thread. */
  attach(files: readonly File[], limits: AttachmentLimits, inThread = false) {
    this.#timeline(inThread)?.attach(files, limits);
  }

  detach(key: string, inThread = false) {
    this.#timeline(inThread)?.detach(key);
  }

  /** After a refusal. */
  resend(requestId: string, inThread = false) {
    this.#timeline(inThread)?.resend(requestId);
  }

  discard(requestId: string, inThread = false) {
    this.#timeline(inThread)?.discard(requestId);
  }

  /** The own user types in the conversation or its thread. */
  typed(inThread = false) {
    this.#timeline(inThread)?.typed(this.#now());
  }

  /**
   * With `keep`, the message keeps only those of its files and gets the new files of the edit as well;
   * without it, its files stay as they are.
   */
  async edit(messageId: string, text: string, keep?: readonly string[], inThread = false) {
    const open = this.#state.open;
    const timeline = this.#timeline(inThread);
    if (!open || !timeline) return;
    const added = timeline.editUploads;
    if (added === null) return; // Not while files still upload.
    const files = keep ? [...keep, ...added] : undefined;
    const message = await this.#api.editMessage(open.id, messageId, text, files);
    timeline.editSaved();
    this.#chat?.show(message);
    this.#thread?.show(message);
  }

  attachToEdit(files: readonly File[], limits: AttachmentLimits, inThread = false) {
    this.#timeline(inThread)?.attachToEdit(files, limits);
  }

  detachFromEdit(key: string, inThread = false) {
    this.#timeline(inThread)?.detachFromEdit(key);
  }

  endEdit(inThread = false) {
    this.#timeline(inThread)?.endEdit();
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

  /** Clears the history of the open conversation for the own user, up to what is on the screen. */
  async clear() {
    const chat = this.#chat;
    const last = chat?.state.messages.at(-1)?.sequence;
    if (!chat || last === undefined) return;
    await this.#api.clearConversation(chat.id, last);
    this.refresh();
  }

  /** For everybody. */
  async deleteConversation(id: string) {
    await this.#api.deleteConversation(id);
    this.refresh();
  }

  /** From the event stream. */
  typing({ conversation, user, thread }: Typing) {
    this.#typing.notice(placeOf(conversation, thread), user);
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
            // Cleared on some device: what is on the screen goes, also in the open thread.
            if (details.visibleAfter > (this.#details?.visibleAfter ?? details.visibleAfter)) {
              chat.restart(details.visibleAfter);
              this.#thread?.restart(details.visibleAfter);
            }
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
    if (!chat) return;
    if (this.#reading) {
      this.#readAgain = true; // Messages may have come since it began.
      return;
    }
    this.#reading = true;
    this.#readAgain = false;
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
      if (this.#readAgain) void this.#markRead();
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
    const writers = (first ? messages.slice(-1) : messages).flatMap(({ author }) =>
      author ? [author.id] : [],
    );
    this.#typing.wrote(placeOf(timeline.id, timeline.thread), writers, !first);
  }

  #showTyping() {
    for (const timeline of [this.#chat, this.#thread]) {
      timeline?.showTyping(this.#typing.at(placeOf(timeline.id, timeline.thread)));
    }
  }

  /** The conversation, or its open thread. */
  #timeline(inThread: boolean) {
    return inThread ? this.#thread : this.#chat;
  }

  #closeChat() {
    this.#chat?.close();
    this.#thread?.close();
    this.#chat = this.#thread = null;
    this.#details = null;
    this.#openFetched = null;
    this.#typing.clear();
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

const unreadIn = (list: readonly ConversationSummary[]) =>
  list.reduce((sum, { unread }) => sum + unread, 0);
