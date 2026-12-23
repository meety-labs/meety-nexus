/** Uploads at once at most: below the Desktop gateway's limit of three, which refuses more. */
export const uploadsAtOnce = 2;

/**
 * The uploads of the signed-in user, from every draft and edit: a few at a time, the others wait in the order they came.
 * A cancelled upload, waiting or running, frees its place at once.
 */
export class UploadQueue {
  readonly #limit: number;
  readonly #waiting: (() => void)[] = [];
  #running = 0;

  constructor(limit = uploadsAtOnce) {
    this.#limit = limit;
  }

  /** Runs `work` when there is a place: at once if there is one. Rejects with the reason of `signal` when it ends
   * while waiting. */
  run<T>(signal: AbortSignal, work: () => Promise<T>): Promise<T> {
    if (signal.aborted) return Promise.reject(signal.reason as Error);
    if (this.#running < this.#limit) {
      this.#running++;
      return this.#go(signal, work);
    }
    return this.#wait(signal).then(() => this.#go(signal, work));
  }

  /** The place is free again when the work ends, or at once when it is cancelled. */
  async #go<T>(signal: AbortSignal, work: () => Promise<T>) {
    let held = true;
    const free = () => {
      if (!held) return;
      held = false;
      signal.removeEventListener('abort', free);
      this.#running--;
      this.#waiting.shift()?.();
    };
    if (signal.aborted) {
      free(); // Cancelled just as its place came free.
      throw signal.reason as Error;
    }
    signal.addEventListener('abort', free, { once: true });
    try {
      return await work();
    } finally {
      free();
    }
  }

  #wait(signal: AbortSignal) {
    return new Promise<void>((resolve, reject) => {
      const start = () => {
        signal.removeEventListener('abort', cancel);
        this.#running++;
        resolve();
      };
      const cancel = () => {
        const index = this.#waiting.indexOf(start);
        if (index >= 0) this.#waiting.splice(index, 1);
        reject(signal.reason as Error);
      };
      this.#waiting.push(start);
      signal.addEventListener('abort', cancel, { once: true });
    });
  }
}
