import { ApiError, waitAfter } from '../protocol';

/** Until it succeeds. Only a refusal that another attempt cannot change ends it earlier: an answer too large is thrown. */
export async function repeat(
  signal: AbortSignal,
  random: () => number,
  work: () => Promise<void>,
): Promise<void> {
  for (let failures = 1; !signal.aborted; failures++) {
    try {
      await work();
      return;
    } catch (error) {
      if (!(error instanceof ApiError)) {
        throw error;
      }
      if (error.signedOut || error.status === 404) {
        return;
      }
      if (error.tooLarge) {
        throw error;
      }
      await pause(Math.max(waitAfter(failures, random), error.retryAfter), signal);
    }
  }
}

/** Resolves after `time`, or at once when `signal` ends the waiting, also if it has already. */
export const pause = (time: number, signal: AbortSignal) =>
  new Promise<void>((resolve) => {
    if (signal.aborted) {
      resolve();
      return;
    }
    const done = () => {
      clearTimeout(timer);
      signal.removeEventListener('abort', done);
      resolve();
    };
    const timer = setTimeout(done, time);
    signal.addEventListener('abort', done);
  });

type Visibility = { isVisible(): boolean; onVisible(listener: () => void): () => void };

/** Somebody looks at the page (see `Platform.isSeen`), in the shape `untilVisible` takes. */
export function seenOf(
  platform: Visibility & { isSeen?(): boolean; onSeen?(listener: () => void): () => void },
): Visibility {
  const { isSeen, onSeen } = platform;
  return isSeen && onSeen
    ? {
        isVisible: () => isSeen.call(platform),
        onVisible: (listener) => onSeen.call(platform, listener),
      }
    : platform;
}

/** Resolves when somebody can see the page, or when `signal` ends the waiting. */
export const untilVisible = (
  platform: { isVisible(): boolean; onVisible(listener: () => void): () => void },
  signal: AbortSignal,
) =>
  new Promise<void>((resolve) => {
    if (platform.isVisible() || signal.aborted) {
      resolve();
      return;
    }
    const done = () => {
      forget();
      signal.removeEventListener('abort', done);
      resolve();
    };
    const forget = platform.onVisible(done);
    signal.addEventListener('abort', done);
  });

/** Resolves when `done` says so after a change, or when `signal` ends the waiting. */
export const until = (
  signal: AbortSignal,
  done: () => boolean,
  onChange: (listener: () => void) => () => void = () => () => undefined,
) =>
  new Promise<void>((resolve) => {
    const check = () => {
      if (done() || signal.aborted) {
        forget();
        signal.removeEventListener('abort', check);
        resolve();
      }
    };
    const forget = onChange(check);
    signal.addEventListener('abort', check);
    check();
  });

/** Work that runs one at a time. Asked for again while it runs, it runs once more afterwards: a burst of
 * asks makes two runs, not one each. */
export class OneAtATime {
  readonly #work: () => Promise<void>;
  #running: Promise<void> | null = null;
  #again = false;

  constructor(work: () => Promise<void>) {
    this.#work = work;
  }

  /** @returns when a run that began after this ask has ended. A failed run waits for the next ask. */
  run(): Promise<void> {
    if (this.#running) {
      this.#again = true;
      return this.#running;
    }
    this.#running = this.#loop();
    return this.#running;
  }

  async #loop() {
    try {
      do {
        this.#again = false;
        try {
          await this.#work();
        } catch {
          // The next ask tries again.
        }
      } while (this.#again);
    } finally {
      this.#running = null;
    }
  }
}
