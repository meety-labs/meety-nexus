import { ApiError } from './api';
import { changedConversationsIn, isCounter, isObject, isTyping, type Typing } from './contract';
import { EventText } from './eventText';
import { waitAfter } from './waits';

export interface ConnectionEvents {
  /** A new stream works. Everything known before is out of date. */
  sync(): void;
  /** A call of the user has changed. */
  call(revision: number): void;
  /** Somebody whom the user may see has come or gone. */
  presence(): void;
  /** Conversations of the user have changed: these, or with `null` any. The event says nothing more. */
  conversations(changed: readonly string[] | null): void;
  /** Another member is typing; a notice that is not understood is left out. */
  typing(typing: Typing): void;
  /** The stream is gone. News do not arrive until the next `sync`. */
  lost(): void;
  /** The server does not know this device any more. No further attempts are made. */
  signedOut(): void;
}

/** An attempt without `sync` has failed after this time. */
const syncTimeout = 5_000;
/** A heartbeat comes every 5 seconds, so a stream that is silent for longer is dead. */
const silenceTimeout = 12_000;
/** When somebody asks, a stream is trusted only if it is not late already. */
const lateAfter = 6_000;

interface Outcome {
  /** It has delivered `sync` and a heartbeat, so the next loss begins with a short wait again. */
  proven: boolean;
  synced: boolean;
  signedOut: boolean;
  retryAfter: number;
}

/** What is no revision ends the stream: the next one begins with `sync`, and everything is fetched. */
function revisionIn(data: string) {
  const news: unknown = JSON.parse(data);
  if (!isObject(news) || !isCounter(news.revision)) {
    throw new Error('An event of the stream has no revision.');
  }
  return news.revision;
}

/** Keeps one event stream open, again and again, until it is stopped. */
export class Connection {
  readonly #open: (signal: AbortSignal) => Promise<ReadableStream<Uint8Array>>;
  readonly #events: ConnectionEvents;
  readonly #random: () => number;
  #stopped = true;
  #stream: AbortController | null = null;
  #synced = false;
  #lastEvent = 0;
  #continue: (() => void) | null = null;
  #hurry = false;

  constructor(
    open: (signal: AbortSignal) => Promise<ReadableStream<Uint8Array>>,
    events: ConnectionEvents,
    random: () => number = Math.random,
  ) {
    this.#open = open;
    this.#events = events;
    this.#random = random;
  }

  start() {
    if (this.#stopped) {
      this.#stopped = false;
      void this.#run();
    }
  }

  /** Final for this object. */
  stop() {
    this.#stopped = true;
    this.#stream?.abort();
    this.#continue?.();
  }

  /** For the moment when a page becomes visible or the network returns: no waiting for the next
   * attempt, and a stream that is late is replaced. */
  check() {
    if (this.#continue || (this.#synced && performance.now() - this.#lastEvent > lateAfter)) {
      this.renew();
    }
  }

  /** For the moment when the computer has slept: nobody can say how old the stream is. */
  renew() {
    if (this.#continue) {
      this.#continue();
    } else if (this.#stream) {
      this.#hurry = true;
      this.#stream.abort();
    }
  }

  async #run() {
    let failures = 0;
    while (!this.#stopped) {
      const outcome = await this.#listen();
      if (this.#stopped) {
        return;
      }
      if (outcome.synced) {
        this.#events.lost();
      }
      if (outcome.signedOut) {
        this.#stopped = true;
        this.#events.signedOut();
        return;
      }
      if (outcome.proven) {
        failures = 0;
      }
      if (!this.#hurry) {
        await this.#pause(waitAfter(failures, this.#random), outcome.retryAfter);
      }
      this.#hurry = false;
      failures++;
    }
  }

  async #listen(): Promise<Outcome> {
    const outcome: Outcome = { proven: false, synced: false, signedOut: false, retryAfter: 0 };
    const stream = new AbortController();
    this.#stream = stream;
    let timer = setTimeout(() => stream.abort(), syncTimeout);
    let reader: ReadableStreamDefaultReader<Uint8Array> | undefined;
    try {
      const opened = (await this.#open(stream.signal)).getReader();
      reader = opened;
      // Not only the abort of the request: nothing may keep a dead stream alive. Cancelling ends a
      // waiting read. One listener for the whole stream, not one wait per read, so that a long stream
      // keeps nothing of the pieces it has read.
      const cancel = () => void opened.cancel().catch(() => undefined);
      stream.signal.addEventListener('abort', cancel, { once: true });
      if (stream.signal.aborted) {
        cancel();
      }
      const text = new EventText();
      while (!stream.signal.aborted) {
        const piece = await opened.read();
        if (piece.done) {
          break;
        }
        for (const event of text.add(piece.value)) {
          if (stream.signal.aborted) {
            break;
          }
          if (!outcome.synced && event.name !== 'sync') {
            continue;
          }
          clearTimeout(timer);
          timer = setTimeout(() => stream.abort(), silenceTimeout);
          this.#lastEvent = performance.now();
          if (event.name === 'sync') {
            outcome.synced = true;
            this.#synced = true;
            this.#events.sync();
          } else if (event.name === 'call') {
            this.#events.call(revisionIn(event.data));
          } else if (event.name === 'presence') {
            this.#events.presence();
          } else if (event.name === 'conversations') {
            this.#events.conversations(changedConversationsIn(event.data));
          } else if (event.name === 'typing') {
            const typing: unknown = JSON.parse(event.data);
            if (isTyping(typing)) this.#events.typing(typing);
          } else if (event.name === 'heartbeat') {
            outcome.proven = true;
          }
        }
      }
    } catch (error) {
      if (error instanceof ApiError) {
        outcome.signedOut = error.signedOut;
        outcome.retryAfter = error.retryAfter;
      }
    } finally {
      clearTimeout(timer);
      this.#synced = false;
      this.#stream = null;
      stream.abort();
      reader?.cancel().catch(() => undefined);
    }
    return outcome;
  }

  /** @param required A waiting time that the server has named. Nothing shortens it. */
  async #pause(wait: number, required: number) {
    if (required > 0) {
      await new Promise<void>((resolve) => setTimeout(resolve, Math.max(wait, required)));
      return;
    }
    await new Promise<void>((resolve) => {
      const timer = setTimeout(resolve, wait);
      this.#continue = () => {
        clearTimeout(timer);
        resolve();
      };
    });
    this.#continue = null;
  }
}
