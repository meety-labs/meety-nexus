import type { Call } from '../protocol';
import type { Noticed } from './noticed';
import type { Platform, RingTone, ToneName } from './platform';
import type { Ringing } from './settings';
import { until } from './work';

/** Plays the tone for the present call: for the called person until somebody answers, for the caller
 * while it rings at the other end. In one page of the browser only; if that one is closed, another
 * one goes on. */
export class Ringer {
  readonly #platform: Platform;
  readonly #noticed: Noticed;
  #playing: { what: string; stop: AbortController } | null = null;
  #preview = new AbortController();

  constructor(platform: Platform, noticed: Noticed) {
    this.#platform = platform;
    this.#noticed = noticed;
  }

  /** @param ringing `null` until the settings are known: nobody who wants silence shall be startled.
   * @param silenced The call that shall not be heard any more. */
  follow(call: Call | null, ringing: Ringing | null, silenced: string | null) {
    const tone = call && this.#toneFor(call, ringing, silenced);
    const what = tone ? `${call.id} ${tone}` : null;
    if (what !== (this.#playing?.what ?? null)) {
      this.stop();
      if (call && tone && what) {
        const stop = new AbortController();
        this.#playing = { what, stop };
        void this.#play(call.id, tone, stop.signal);
      }
    }
  }

  stop() {
    this.#preview.abort();
    this.#playing?.stop.abort();
    this.#playing = null;
  }

  /** Once, to choose a tone. */
  async preview(tone: ToneName) {
    this.#preview.abort();
    const { signal } = (this.#preview = new AbortController());
    await this.#platform.sound.play(tone, signal, true);
  }

  #toneFor(call: Call, ringing: Ringing | null, silenced: string | null) {
    if (call.role === 'caller') {
      return ['notified', 'ringing'].includes(call.state) ? 'waiting' : null;
    }
    // Whoever has the page that becomes the meeting has accepted already.
    const rings =
      ['connecting', 'notified', 'ringing'].includes(call.state) && !this.#platform.becomesMeeting;
    return rings && ringing?.sound && silenced !== call.id ? ringing.tone : null;
  }

  async #play(call: string, tone: RingTone | 'waiting', signal: AbortSignal) {
    const { sound } = this.#platform;
    // A page that is not allowed to play must not keep the others from it.
    await until(
      signal,
      () => sound.ready,
      (listener) => sound.onReady(listener),
    );
    if (signal.aborted) {
      return;
    }
    await this.#platform.alone('nexus-ringing', signal, async () => {
      if (signal.aborted || !(await sound.play(tone, signal))) {
        return;
      }
      this.#noticed.tell(call);
      await until(signal, () => false);
    });
  }
}
