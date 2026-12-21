import type { Api, SettingsAnswer } from '../protocol';
import { messageTones, ringTones, type MessageTone, type RingTone } from './platform';
import { repeat } from './work';

/** How incoming calls ring, and how new messages sound. */
export interface Ringing {
  sound: boolean;
  tone: RingTone;
  messageSound: boolean;
  messageTone: MessageTone;
}

type Values = Readonly<Record<string, string>>;

/** For every client: `off` means that the user wants no ringing sound. */
const soundKey = 'ring.sound';
/** Only for this client, because others have other tones. */
const toneKey = 'web.ringtone';
/** For every client: `off` means no sound for new messages. */
const messageSoundKey = 'message.sound';
const messageToneKey = 'web.messagetone';

const ringingOf = (values: Values): Ringing => ({
  sound: values[soundKey] !== 'off',
  tone: ringTones.find((tone) => tone === values[toneKey]) ?? 'classic',
  messageSound: values[messageSoundKey] !== 'off',
  messageTone: messageTones.find((tone) => tone === values[messageToneKey]) ?? 'pop',
});

/** The settings of the user on all devices. Those of other clients stay as they are. */
export class Settings {
  readonly #api: Api;
  readonly #random: () => number;
  readonly #changed: (ringing: Ringing) => void;
  #values: Values = {};
  #version: number | null = null;
  /** What the server has, as far as known; `null` while there is no connection. */
  #wanted: number | null = null;
  #loading = new AbortController();
  #life = new AbortController();
  #changes = Promise.resolve();
  #open = 0;

  constructor(api: Api, random: () => number, changed: (ringing: Ringing) => void) {
    this.#api = api;
    this.#random = random;
    this.#changed = changed;
  }

  /** @param version What the server has, or `null` without a connection. */
  follow(version: number | null) {
    if (version === this.#wanted) {
      return;
    }
    this.#wanted = version;
    this.#refresh();
  }

  /** For another user. */
  forget() {
    this.#loading.abort();
    this.#life.abort();
    this.#life = new AbortController();
    this.#values = {};
    this.#version = null;
    this.#wanted = null;
    this.#changes = Promise.resolve();
    this.#open = 0;
  }

  /** Counts at once. If it cannot be saved, the old value comes back. */
  change(ringing: Partial<Ringing>) {
    const values: Record<string, string> = {};
    if (ringing.sound !== undefined) {
      values[soundKey] = ringing.sound ? 'on' : 'off';
    }
    if (ringing.tone) {
      values[toneKey] = ringing.tone;
    }
    if (ringing.messageSound !== undefined) {
      values[messageSoundKey] = ringing.messageSound ? 'on' : 'off';
    }
    if (ringing.messageTone) {
      values[messageToneKey] = ringing.messageTone;
    }
    const { signal } = this.#life;
    this.#loading.abort(); // Its answer could be from before this change.
    this.#open++;
    this.#show({ ...this.#values, ...values });
    // One after the other, so that the last click wins.
    const saved = this.#changes.then(async () => {
      if (signal.aborted) {
        return;
      }
      let answer: SettingsAnswer | null = null;
      try {
        answer = await this.#api.changeSettings(values, signal);
      } finally {
        if (!signal.aborted && --this.#open === 0) {
          if (answer) {
            this.#apply(answer);
          } else {
            this.#version = null; // Unknown whether it was saved.
          }
          this.#refresh();
        }
      }
    });
    this.#changes = saved.catch(() => undefined);
    return saved;
  }

  #refresh() {
    this.#loading.abort();
    if (this.#wanted === null || this.#wanted === this.#version || this.#open > 0) {
      return;
    }
    const { signal } = (this.#loading = new AbortController());
    void repeat(signal, this.#random, async () => {
      const answer = await this.#api.settings(signal);
      if (!signal.aborted) {
        this.#apply(answer);
      }
    });
  }

  #apply({ version, settings }: SettingsAnswer) {
    this.#version = version;
    this.#show(settings);
  }

  #show(values: Values) {
    this.#values = values;
    this.#changed(ringingOf(values));
  }
}
