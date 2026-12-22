/** How long a notice of typing counts; members repeat it while they type. */
export const typingShown = 6_000;
/** How long after a message a notice of typing from its writer is taken as late. */
const typingLate = 2_000;

/** Where somebody types: a conversation, or the thread of one of its messages. */
export const placeOf = (conversation: string, thread: string | null) =>
  `${conversation}|${thread ?? ''}`;

/** How often the own typing is told. */
const typingTold = 3_000;

/** The own typing in one place, told to the others at most every few seconds. */
export class OwnTyping {
  readonly #tell: () => void;
  #told = -Infinity;

  /** @param tell Tells the server; a lost notice does not matter. */
  constructor(tell: () => void) {
    this.#tell = tell;
  }

  typed(now: number) {
    if (now - this.#told < typingTold) return;
    this.#told = now;
    this.#tell();
  }

  /** After a message: the next typing is new. */
  sent() {
    this.#told = -Infinity;
  }
}

/**
 * Who of the others types where, for a few seconds after each notice. A notice that comes just
 * after a message of its writer is late and ignored; a message ends the typing of its writer.
 */
export class TypingBoard {
  readonly #now: () => number;
  readonly #changed: () => void;
  /** Until when each user types, by place. */
  readonly #typing = new Map<string, Map<string, number>>();
  /** Until when notices are late, by place and writer. */
  readonly #late = new Map<string, number>();
  #timer: ReturnType<typeof setTimeout> | undefined;

  /** @param changed Called when somebody starts or stops typing, also when the time is up. */
  constructor(now: () => number, changed: () => void) {
    this.#now = now;
    this.#changed = changed;
  }

  /** From the event stream. */
  notice(place: string, user: string) {
    if ((this.#late.get(`${place}|${user}`) ?? -Infinity) > this.#now()) return;
    const users = this.#typing.get(place) ?? new Map<string, number>();
    users.set(user, this.#now() + typingShown);
    this.#typing.set(place, users);
    this.#update();
  }

  /**
   * These users have written here, so they have stopped typing.
   * @param late Whether a notice from them may still be on its way: not for what was there before.
   */
  wrote(place: string, writers: Iterable<string>, late: boolean) {
    const until = this.#now() + typingLate;
    for (const writer of writers) {
      this.#typing.get(place)?.delete(writer);
      if (late) this.#late.set(`${place}|${writer}`, until);
    }
    for (const [key, quiet] of this.#late) {
      if (quiet <= this.#now()) this.#late.delete(key);
    }
    this.#update();
  }

  /** The users who type at a place now, in the order of their first notice. */
  at(place: string): string[] {
    return [...(this.#typing.get(place)?.keys() ?? [])];
  }

  clear() {
    clearTimeout(this.#timer);
    this.#typing.clear();
    this.#late.clear();
  }

  /** Forgets who stopped, tells, and waits for the next one to stop. */
  #update() {
    clearTimeout(this.#timer);
    const now = this.#now();
    let next = Infinity;
    for (const [place, users] of this.#typing) {
      for (const [user, until] of users) {
        if (until <= now) users.delete(user);
        else next = Math.min(next, until);
      }
      if (users.size === 0) this.#typing.delete(place);
    }
    this.#changed();
    if (next !== Infinity) this.#timer = setTimeout(() => this.#update(), next - now);
  }
}
