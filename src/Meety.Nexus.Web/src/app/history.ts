import { ApiError, type Api, type HistoryPage, type PastCall } from '../protocol';
import type { Platform } from './platform';
import { repeat, seenOf, untilVisible } from './work';

export interface HistoryState {
  missedOnly: boolean;
  /** Newest first. `null` until the first answer. */
  calls: readonly PastCall[] | null;
  /** There are older ones. */
  more: boolean;
  /** Missed calls that this user has not seen on any device. */
  unseen: number;
  /** The calls to point out as new: until the user comes back to the page the next time. */
  fresh: ReadonlySet<string>;
}

/** A refresh fetches at most so many pages again; older calls can be loaded again by hand. */
const refreshedPages = 5;

export const noHistory: HistoryState = {
  missedOnly: false,
  calls: null,
  more: false,
  unseen: 0,
  fresh: new Set(),
};

/** The calls that are over. The server is asked again whenever something has changed. */
export class History {
  readonly #api: Api;
  readonly #platform: Platform;
  readonly #random: () => number;
  readonly #changed: (state: HistoryState) => void;
  #state = noHistory;
  /** Of the calls on the screen. */
  #revision: number | null = null;
  /** New calls of which the server knows that they have been seen. */
  #told = new Set<string>();
  #loading = new AbortController();
  /** Counts up with every refresh: an answer for an older one is out of date. */
  #generation = 0;
  /** How many calls the user wants to see: those on the screen, and one more after "Show older". */
  #wanted = 0;
  /** A refresh is fetching pages: it also fetches what "Show older" asks for meanwhile. */
  #refreshing = false;
  /** "Show older" was asked for during a refresh, which may stop before it has fetched them. */
  #olderAsked = false;
  /** How many places show the history now. Only they count as seen. */
  #looking = 0;
  readonly #lookers = new Set<() => void>();
  /** Visible, and the history is on it. */
  readonly #seeing = {
    isVisible: () => this.#looking > 0 && seenOf(this.#platform).isVisible(),
    onVisible: (listener: () => void) => {
      const forget = seenOf(this.#platform).onVisible(listener);
      this.#lookers.add(listener);
      return () => {
        forget();
        this.#lookers.delete(listener);
      };
    },
  };

  constructor(
    api: Api,
    platform: Platform,
    random: () => number,
    changed: (state: HistoryState) => void,
  ) {
    this.#api = api;
    this.#platform = platform;
    this.#random = random;
    this.#changed = changed;
  }

  /** Fetches the newest calls until that succeeds, and reports that the user has seen them as soon
   * as somebody can see them: see `look`. */
  refresh() {
    this.stop();
    const { signal } = (this.#loading = new AbortController());
    const { missedOnly } = this.#state;
    void repeat(signal, this.#random, async () => {
      this.#refreshing = true;
      const page = await this.#visible(missedOnly, signal).finally(() => {
        if (!signal.aborted) {
          this.#refreshing = false;
        }
      });
      if (signal.aborted) {
        return;
      }
      const wanted = this.#wanted;
      const olderAsked = this.#olderAsked;
      this.#olderAsked = false;
      this.#show(page);
      if (olderAsked && page.more && page.calls.length < wanted) {
        void this.older().catch(() => undefined); // The refresh stopped at its limit of pages.
      }
      if (page.newMissed === 0) {
        return;
      }
      // Each listener checks again whether it can go on.
      while (!signal.aborted && !this.#seeing.isVisible()) {
        await untilVisible(this.#seeing, signal);
      }
      if (signal.aborted) {
        return;
      }
      // Refused if something has changed. Then the next refresh is on its way.
      const { refused, revision } = await this.#api.historySeen(page.revision, signal);
      if (refused === null && !signal.aborted) {
        page.calls.filter((call) => call.new).forEach((call) => this.#told.add(call.id));
        this.#revision = revision;
        this.#update({ unseen: 0 });
      }
    });
  }

  /** The history is on the screen until the returned function is called. */
  look() {
    this.#looking++;
    this.#lookers.forEach((listener) => listener());
    return () => {
      this.#looking--;
    };
  }

  /** The calls stay on the screen, but nothing is fetched or reported. */
  stop() {
    this.#loading.abort();
    this.#generation++;
    this.#refreshing = false;
    this.#olderAsked = false;
  }

  /** For another user. */
  forget() {
    this.stop();
    this.#wanted = 0;
    this.#revision = null;
    this.#told.clear();
    this.#state = noHistory;
    this.#platform.badge?.(0);
  }

  /** The user has come back to the page: what they saw the last time is not new any more. */
  seenAgain() {
    const fresh = [...this.#state.fresh].filter((id) => !this.#told.has(id));
    this.#told.clear();
    this.#update({ fresh: new Set(fresh) });
  }

  filter(missedOnly: boolean) {
    if (missedOnly !== this.#state.missedOnly) {
      this.#wanted = 0;
      this.#update({ missedOnly, calls: null, more: false });
      this.refresh();
    }
  }

  async older() {
    const { missedOnly, calls } = this.#state;
    const before = calls?.at(-1)?.id;
    if (!before) {
      return;
    }
    this.#wanted = calls.length + 1;
    if (this.#refreshing) {
      this.#olderAsked = true; // Its answer would be replaced; the refresh fetches them, or older() after it.
      return;
    }
    const generation = this.#generation;
    const page = await this.#api.history({ missedOnly, before });
    const now = this.#state;
    if (
      generation === this.#generation &&
      now.missedOnly === missedOnly &&
      now.calls?.at(-1)?.id === before
    ) {
      const known = new Set(now.calls.map(({ id }) => id));
      const added = page.calls.filter(({ id }) => !known.has(id));
      // A page that brings nothing new would bring nothing new again.
      this.#update({ calls: [...now.calls, ...added], more: page.more && added.length > 0 });
      this.#wanted = now.calls.length + added.length;
    }
  }

  /** Only what is on the screen: if a call has come meanwhile, it fails and shows that call. */
  async clear() {
    if (this.#revision === null) {
      return;
    }
    const { refused } = await this.#api.clearHistory(this.#revision);
    if (refused === null) {
      this.#update({ calls: [], more: false, unseen: 0, fresh: new Set() });
    }
    this.refresh();
    if (refused !== null) {
      throw new ApiError(409, refused);
    }
  }

  /** The newest calls, and as many older ones as the user wants to see, up to `refreshedPages`. Those
   * are fetched again too, because names, accounts and what is kept may have changed. */
  async #visible(missedOnly: boolean, signal: AbortSignal): Promise<HistoryPage> {
    this.#wanted = Math.max(this.#wanted, this.#state.calls?.length ?? 0);
    const page = await this.#api.history({ missedOnly }, signal);
    const known = new Set(page.calls.map(({ id }) => id));
    let { calls, more } = page;
    // `#wanted` is read again each time: "Show older" may ask for more meanwhile.
    for (let pages = 1; more && calls.length < this.#wanted && pages < refreshedPages; pages++) {
      const older = await this.#api.history({ missedOnly, before: calls.at(-1)?.id }, signal);
      const added = older.calls.filter(({ id }) => !known.has(id));
      // Changed meanwhile, and the news brings another refresh; or a page that does not move on.
      if (signal.aborted || older.revision !== page.revision || added.length === 0) {
        break;
      }
      added.forEach(({ id }) => known.add(id));
      calls = [...calls, ...added];
      more = older.more;
    }
    return { ...page, calls, more };
  }

  #show(page: HistoryPage) {
    const { fresh } = this.#state;
    this.#revision = page.revision;
    this.#wanted = page.calls.length;
    this.#update({
      calls: page.calls,
      more: page.more,
      unseen: page.newMissed,
      fresh: new Set([
        ...[...fresh].filter((id) => this.#told.has(id)),
        ...page.calls.filter((call) => call.new).map((call) => call.id),
      ]),
    });
  }

  #update(change: Partial<HistoryState>) {
    // Always: the service worker may have changed the icon while this page slept.
    if (change.unseen !== undefined) {
      this.#platform.badge?.(change.unseen);
    }
    this.#state = { ...this.#state, ...change };
    this.#changed(this.#state);
  }
}
