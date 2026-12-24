import type {
  Api,
  AttachmentLimits,
  ChatMessage,
  ConversationDetails,
  ConversationSummary,
  Typing,
} from '../protocol';
import { EditConflict } from '../protocol';
import { ConversationList, noList, type ListState } from './conversationList';
import { Outboxes } from './outbox';
import type { Platform, ShownMessages } from './platform';
import { UploadQueue } from './uploads';
import { Timeline, type TimelineState } from './timeline';
import { placeOf, TypingBoard } from './typing';
import { seenOf, untilVisible } from './work';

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

export interface ConversationsState extends ListState {
  open: ChatState | null;
}

export const noConversations: ConversationsState = { ...noList, open: null };

/** The conversations of the user. The server says which conversations have changed, or that all may have: then the
 * list is read again, and the conversation on the screen with its open thread if it is among them. */
export class Conversations {
  readonly #api: Api;
  readonly #platform: Platform;
  /** Somebody looks at the page: only then is a message read, and only otherwise shown by the system. */
  readonly #seen: ReturnType<typeof seenOf>;
  readonly #random: () => number;
  readonly #changed: (state: ConversationsState) => void;
  readonly #now: () => number;
  /** The own user, `null` while unknown. */
  readonly #me: () => string | null;
  /** A message of somebody else has come that is not on a visible screen. */
  readonly #incoming: (heard: ShownMessages[]) => void;
  #state = noConversations;
  /** From the event stream: `null` without a connection. */
  #news: number | null = null;
  #watchers = 0;
  readonly #list: ConversationList;
  /** Messages on their way, also to conversations that are not on the screen. */
  readonly #outboxes: Outboxes;
  /** All uploads of the user, a few at a time. */
  readonly #uploads = new UploadQueue();
  /** Changed since it was read last. */
  #listStale = true;
  #openStale = true;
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
    }: {
      now?: () => number;
      me?: () => string | null;
      /** New messages of others; empty for replies in the open thread. */
      incoming?: (heard: ShownMessages[]) => void;
    } = {},
  ) {
    this.#api = api;
    this.#platform = platform;
    this.#seen = seenOf(platform);
    this.#random = random;
    this.#changed = changed;
    this.#now = now;
    this.#me = me;
    this.#incoming = incoming;
    this.#typing = new TypingBoard(now, () => this.#showTyping());
    this.#outboxes = new Outboxes(api, random);
    this.#list = new ConversationList(api, random, (list, before) => {
      if (before !== undefined) this.#hear(list.list ?? [], before);
      this.#set({ ...this.#state, ...list });
    });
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

  /**
   * @param news `null` without a connection. What is known stays.
   * @param changed The conversations that have changed with this news; `null`: all may have.
   */
  follow(news: number | null, changed: readonly string[] | null = null) {
    if (news !== null && news !== this.#news) this.#stale(changed);
    this.#news = news;
    this.#look();
  }

  /** For another user. */
  forget() {
    this.#list.forget();
    this.#outboxes.forget();
    this.#closeChat();
    this.#listStale = true;
    this.#set(noConversations);
  }

  /** Shows one conversation. @returns what closes it; unsent messages go on to be sent. */
  open(id: string) {
    this.#closeChat();
    const chat = new Timeline(
      this.#api,
      this.#random,
      id,
      null,
      () => this.#show(),
      (news, first) => this.#wrote(chat, news, first),
      {
        outbox: this.#outboxes.of(id, null),
        uploads: this.#uploads,
        thumbnail: this.#platform.thumbnail,
      },
    );
    this.#chat = chat;
    this.#details = null;
    this.#openStale = true;
    this.#show();
    this.#look();
    const forget = this.#seen.onVisible(() => void this.#markRead());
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
        if (!first && others && !this.#seen.isVisible()) this.#incoming([]);
      },
      {
        outbox: this.#outboxes.of(chat.id, root),
        uploads: this.#uploads,
        thumbnail: this.#platform.thumbnail,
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
  more() {
    return this.#list.more();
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

  /** Tries refused files again: of the draft, or with `inEdit` of the edit. */
  retryFiles(inThread = false, inEdit = false) {
    this.#timeline(inThread)?.retryFiles(inEdit);
  }

  leaveOutFailedFiles(inThread = false, inEdit = false) {
    this.#timeline(inThread)?.leaveOutFailedFiles(inEdit);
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
   * without it, its files stay as they are. `revision` is the content revision that the edit began from: if the
   * message changed since, it shows as it is now, and the edit fails with `EditConflict`.
   * @returns whether it was saved; not while new files still upload or were refused and not left out: then nothing
   * is sent, and the edit stays as it is.
   */
  async edit(
    messageId: string,
    revision: number,
    text: string,
    keep?: readonly string[],
    inThread = false,
  ) {
    const open = this.#state.open;
    const timeline = this.#timeline(inThread);
    if (!open || !timeline) return false;
    const added = timeline.editUploads;
    if (added === null) return false; // Not while files still upload, or were refused.
    const files = keep ? [...keep, ...added] : undefined;
    const message = await this.#api
      .editMessage(open.id, messageId, revision, text, files)
      .catch((error: unknown) => {
        if (error instanceof EditConflict) {
          this.#chat?.show(error.current);
          this.#thread?.show(error.current);
        }
        throw error;
      });
    timeline.editSaved();
    this.#chat?.show(message);
    this.#thread?.show(message);
    return true;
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
    this.#stale(null);
    this.#look();
  }

  /** @param changed `null`: all. Every change is in the list. */
  #stale(changed: readonly string[] | null) {
    this.#listStale = true;
    const open = this.#chat?.id;
    if (changed === null || (open !== undefined && changed.includes(open))) this.#openStale = true;
  }

  /** Reads again what is stale and on the screen. */
  #look() {
    if (this.#news === null) return;
    if (this.#watchers > 0 && this.#listStale) {
      this.#listStale = false;
      void this.#list.refresh();
    }
    const chat = this.#chat;
    if (chat && this.#openStale) {
      this.#openStale = false;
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
      await untilVisible(this.#seen, chat.signal);
      const last = chat.state.messages.at(-1)?.sequence ?? 0;
      const details = this.#details;
      if (this.#chat !== chat || !details || last <= details.readUpTo) return;
      await this.#api.markRead(chat.id, last);
      // Details may have come meanwhile: the read position moves forward on what is there now.
      const now = this.#details;
      if (this.#chat !== chat || !now) return;
      this.#details = { ...now, readUpTo: Math.max(now.readUpTo, last) };
      this.#list.read(chat.id, last);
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
  #hear(list: readonly ConversationSummary[], before: readonly ConversationSummary[] | null) {
    if (!before) return;
    const known = new Map(before.map(({ id, last }) => [id, last?.sequence ?? 0]));
    const looking = this.#seen.isVisible() ? this.#chat?.id : undefined;
    const heard = list.flatMap(({ id, kind, last, readUpTo, unread }) =>
      last?.author &&
      !last.deletedAt &&
      last.sequence > (known.get(id) ?? 0) &&
      last.sequence > readUpTo &&
      this.#fromOthers(last.author) &&
      id !== looking
        ? [
            {
              conversation: id,
              sender: last.author.displayName,
              count: unread,
              group: kind === 'group',
            },
          ]
        : [],
    );
    if (heard.length > 0) this.#incoming(heard);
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
