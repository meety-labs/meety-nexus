import type { Notifications, Platform, ShownCall, ShownMessages, Sound, ToneName } from '../app';

/** Sound in memory: what is playing now, and what was played once. */
export class FakeSound implements Sound {
  possible = true;
  ready = true;
  playing: ToneName[] = [];
  once: ToneName[] = [];
  readonly #listeners = new Set<() => void>();

  onReady(listener: () => void) {
    this.#listeners.add(listener);
    return () => this.#listeners.delete(listener);
  }

  unlock() {
    this.ready = true;
    this.#listeners.forEach((listener) => listener());
    return Promise.resolve();
  }

  play(tone: ToneName, signal: AbortSignal, once = false) {
    if (once) {
      this.once.push(tone);
    } else {
      this.playing.push(tone);
      signal.addEventListener('abort', () => this.playing.splice(this.playing.indexOf(tone), 1));
    }
    return Promise.resolve(true);
  }
}

/** Notifications in memory: the names of the people that they show, with `!` if they make a sound. */
export class FakeNotifications implements Notifications {
  permission: Notifications['permission'] = 'default';
  /** As on Android: no calls from the page, messages through the service worker. */
  showsMessages?: boolean;
  shown: string[] = [];
  readonly #listeners = new Set<() => void>();

  onChange(listener: () => void) {
    this.#listeners.add(listener);
    return () => this.#listeners.delete(listener);
  }

  ask() {
    this.permission = 'granted';
    this.#listeners.forEach((listener) => listener());
    return Promise.resolve();
  }

  /** Messages shown, and what a click on the last of them does. */
  messages: ShownMessages[] = [];
  click: () => void = () => undefined;

  showMessages(messages: ShownMessages, onOpen: () => void) {
    this.messages.push(messages);
    this.click = onOpen;
  }

  show({ name, silent }: ShownCall, signal: AbortSignal) {
    const text = silent ? name : `${name}!`;
    this.shown.push(text);
    signal.addEventListener('abort', () => this.shown.splice(this.shown.indexOf(text), 1));
    return Promise.resolve(true);
  }
}

/** Pages of one browser. Give several platforms the same one. */
export class FakeBrowser {
  readonly silence = new Set<(call: string) => void>();
  readonly #last = new Map<string, Promise<void>>();

  alone(name: string, signal: AbortSignal, work: () => Promise<void>) {
    const last = this.#last.get(name) ?? Promise.resolve();
    const turn = last.then(() => (signal.aborted ? undefined : work()));
    this.#last.set(name, turn);
    return turn;
  }
}

export const fakePlatform = (
  rest: Partial<Platform> = {},
  sound: Sound = new FakeSound(),
  browser = new FakeBrowser(),
): Platform => ({
  deviceName: 'Chrome on Linux',
  isVisible: () => true,
  onVisible: () => () => undefined,
  onOnline: () => () => undefined,
  onWake: () => () => undefined,
  becomesMeeting: false,
  openMeetingPage: () => () => undefined,
  onCode: () => () => undefined,
  forgetCode: () => undefined,
  copy: () => Promise.resolve(),
  enter: () => undefined,
  leave: () => undefined,
  sound,
  notifications: new FakeNotifications(),
  alone: (name, signal, work) => browser.alone(name, signal, work),
  shareSilence: (call) => browser.silence.forEach((listener) => listener(call)),
  onSilence: (listener) => {
    browser.silence.add(listener);
    return () => browser.silence.delete(listener);
  },
  ...rest,
});
