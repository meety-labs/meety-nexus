import { ApiError, type Api } from './api';
import { CallOnScreen } from './callOnScreen';
import { Connection } from './connection';
import type { Typing } from './contract';
import type { ActionResult, Call, CallAction, StartOrder } from './types';
import { waitAfter } from './waits';

export interface Snapshot {
  /** Only with `connected` can the user be reached. */
  connection: 'connecting' | 'connected' | 'signedOut';
  /** False while something newer is known to exist. */
  upToDate: boolean;
  call: Call | null;
  /** Grows with every change to the calls of the user, also to the history. `null` if unknown. */
  revision: number | null;
  settingsVersion: number | null;
  /** Another number: ask again who is connected. `null` if nothing can be known. */
  presence: number | null;
  /** Another number: ask again for the conversations. `null` without a connection. */
  conversations: number | null;
  /** The conversations that have changed with that number; `null`: all may have. */
  changedConversations: readonly string[] | null;
}

/** The connection of one signed-in device: it listens, fetches what has changed, and passes on what
 * the user does. */
export class Session {
  readonly #api: Api;
  readonly #random: () => number;
  readonly #connection: Connection;
  readonly #screen = new CallOnScreen();
  readonly #listeners = new Set<() => void>();
  readonly #typing = new Set<(typing: Typing) => void>();
  #snapshot: Snapshot = {
    connection: 'connecting',
    upToDate: false,
    call: null,
    revision: null,
    settingsVersion: null,
    presence: null,
    conversations: null,
    changedConversations: null,
  };
  #news = 0;
  #round: Round | null = null;
  readonly #end = new AbortController();

  constructor(api: Api, random: () => number = Math.random) {
    this.#api = api;
    this.#random = random;
    const stream = crypto.randomUUID();
    this.#connection = new Connection(
      (signal) => api.events(stream, signal),
      {
        sync: () => {
          this.#round?.end();
          this.#screen.forgetRevision();
          this.#round = new Round(
            (signal) => this.#fetch(signal),
            () => this.#update({ upToDate: this.#snapshot.connection === 'connected' }),
            this.#signedOut,
            this.#random,
          );
          this.#update({
            connection: 'connected',
            upToDate: false,
            presence: ++this.#news,
            conversations: this.#news,
            changedConversations: null,
          });
          this.#round.fetch();
        },
        call: (revision) => {
          if (this.#screen.isNews(revision)) {
            this.#update({ upToDate: false });
            this.#round?.fetch();
          }
        },
        presence: () => this.#update({ presence: ++this.#news }),
        conversations: (changed) =>
          this.#update({ conversations: ++this.#news, changedConversations: changed }),
        typing: (typing) => this.#typing.forEach((listener) => listener(typing)),
        lost: () =>
          this.#update({
            connection: 'connecting',
            upToDate: false,
            presence: null,
            conversations: null,
            changedConversations: null,
          }),
        signedOut: () => this.#signedOut(),
      },
      random,
    );
  }

  start = () => this.#connection.start();

  /** Ends with `stop`: requests of this session are cancelled, and nothing is sent any more. */
  get signal() {
    return this.#end.signal;
  }

  /** Final for this object. */
  stop = () => {
    this.#end.abort();
    this.#connection.stop();
    this.#round?.end();
  };

  check = () => this.#connection.check();

  renew = () => this.#connection.renew();

  getSnapshot = () => this.#snapshot;

  /** Notices of typing, as they come. @returns what ends the listening. */
  onTyping = (listener: (typing: Typing) => void) => {
    this.#typing.add(listener);
    return () => {
      this.#typing.delete(listener);
    };
  };

  subscribe = (listener: () => void) => {
    this.#listeners.add(listener);
    return () => {
      this.#listeners.delete(listener);
    };
  };

  call = (order: StartOrder) =>
    this.#act(
      () => this.#api.start(order, this.signal),
      (result) => this.#screen.started(result),
    );

  act = (id: string, action: CallAction) =>
    this.#act(
      () => this.#api.act(id, action, this.signal),
      (result) => this.#screen.action(result),
    );

  dismiss = (id: string) => {
    this.#screen.dismiss(id);
    this.#update({});
  };

  /** The answer changes the screen only if no new stream has begun since the request. The caller
   * gets it in any case. */
  async #act(send: () => Promise<ActionResult>, apply: (result: ActionResult) => void) {
    this.signal.throwIfAborted();
    const round = this.#round;
    try {
      const result = await send();
      if (round && !round.ended) {
        apply(result);
        this.#update({});
      }
      return result;
    } catch (error) {
      if (error instanceof ApiError && error.signedOut) {
        this.#signedOut();
      }
      throw error;
    }
  }

  async #fetch(signal: AbortSignal) {
    const situation = await this.#api.current(signal);
    if (signal.aborted) {
      return;
    }
    this.#screen.situation(situation);
    this.#update({});

    const unclear = this.#screen.unclear;
    if (unclear) {
      try {
        const call = await this.#api.call(unclear, signal);
        if (!signal.aborted) {
          this.#screen.one(call);
        }
      } catch (error) {
        if (!(error instanceof ApiError && error.status === 404)) {
          throw error;
        }
        this.#screen.dismiss(unclear);
      }
    }
    this.#update({});
  }

  #signedOut = () => {
    this.stop();
    this.#update({
      connection: 'signedOut',
      upToDate: false,
      presence: null,
      conversations: null,
      changedConversations: null,
    });
  };

  #update(
    change: Partial<
      Pick<
        Snapshot,
        'connection' | 'upToDate' | 'presence' | 'conversations' | 'changedConversations'
      >
    >,
  ) {
    const { call, revision, settingsVersion } = this.#screen;
    const last = this.#snapshot;
    const next = { ...last, ...change, call, revision, settingsVersion };
    if (
      next.connection !== last.connection ||
      next.upToDate !== last.upToDate ||
      next.presence !== last.presence ||
      next.conversations !== last.conversations ||
      next.call !== last.call ||
      next.revision !== last.revision
    ) {
      this.#snapshot = next;
      this.#listeners.forEach((listener) => listener());
    }
  }
}

/** The fetches that belong to one stream: one at a time, and repeated until one succeeds. */
class Round {
  readonly #work: (signal: AbortSignal) => Promise<void>;
  readonly #done: () => void;
  readonly #signedOut: () => void;
  readonly #random: () => number;
  readonly #end = new AbortController();
  #running = false;
  #again = false;

  /** @param done Nothing newer is known any more. */
  constructor(
    work: (signal: AbortSignal) => Promise<void>,
    done: () => void,
    signedOut: () => void,
    random: () => number,
  ) {
    this.#work = work;
    this.#done = done;
    this.#signedOut = signedOut;
    this.#random = random;
  }

  get ended() {
    return this.#end.signal.aborted;
  }

  end() {
    this.#end.abort();
  }

  fetch() {
    this.#again = true;
    if (!this.#running) {
      this.#running = true;
      void this.#run();
    }
  }

  async #run() {
    let failures = 0;
    while (this.#again && !this.ended) {
      this.#again = false;
      try {
        await this.#work(this.#end.signal);
        failures = 0;
      } catch (error) {
        if (this.ended) {
          return;
        }
        if (error instanceof ApiError && error.signedOut) {
          this.#signedOut();
          return;
        }
        this.#again = true;
        const wait = Math.max(
          waitAfter(failures, this.#random),
          error instanceof ApiError ? error.retryAfter : 0,
        );
        failures++;
        await new Promise((resolve) => setTimeout(resolve, wait));
      }
    }
    this.#running = false;
    if (!this.ended) {
      this.#done();
    }
  }
}
