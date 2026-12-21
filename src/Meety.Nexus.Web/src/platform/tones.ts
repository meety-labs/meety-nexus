/** The sounds are calculated, so there are no files to load and no licenses to respect. */

import type { ToneName } from '../app';

interface Note {
  /** Seconds from the beginning. */
  at: number;
  lasts: number;
  /** Hertz; several sound together. */
  pitches: number[];
  /** Like a bell instead of an even sound. */
  fades?: boolean;
}

interface Tone {
  /** Seconds until it begins again. */
  period: number;
  /** 0 to 1. */
  volume: number;
  notes: Note[];
}

export const tones: Record<ToneName, Tone> = {
  classic: {
    period: 3,
    volume: 0.5,
    notes: [
      { at: 0, lasts: 0.4, pitches: [400, 450] },
      { at: 0.6, lasts: 0.4, pitches: [400, 450] },
    ],
  },
  chime: {
    period: 3,
    volume: 0.6,
    notes: [
      { at: 0, lasts: 0.9, pitches: [659.3, 1318.5], fades: true },
      { at: 0.25, lasts: 0.9, pitches: [784, 1568], fades: true },
      { at: 0.5, lasts: 1.5, pitches: [1046.5, 2093], fades: true },
    ],
  },
  soft: {
    period: 4,
    volume: 0.4,
    notes: [
      { at: 0, lasts: 1.2, pitches: [392], fades: true },
      { at: 0.5, lasts: 1.6, pitches: [523.3], fades: true },
    ],
  },
  // For new messages: short, played once.
  pop: {
    period: 0.45,
    volume: 0.35,
    notes: [
      { at: 0, lasts: 0.12, pitches: [880], fades: true },
      { at: 0.09, lasts: 0.22, pitches: [1318.5], fades: true },
    ],
  },
  ding: {
    period: 1,
    volume: 0.3,
    notes: [{ at: 0, lasts: 0.75, pitches: [1568, 3136], fades: true }],
  },
  knock: {
    period: 0.4,
    volume: 0.45,
    notes: [
      { at: 0, lasts: 0.07, pitches: [220, 330], fades: true },
      { at: 0.16, lasts: 0.07, pitches: [220, 330], fades: true },
    ],
  },
  // What a caller hears while it rings at the other end: the European ringing tone.
  waiting: {
    period: 5,
    volume: 0.15,
    notes: [{ at: 0, lasts: 1, pitches: [425] }],
  },
};

const rise = 0.01;

/** One period as samples from -1 to 1. It begins and ends in silence, so it can be repeated without
 * a click. */
export function samplesOf({ period, volume, notes }: Tone, sampleRate: number) {
  const samples = new Float32Array(Math.round(period * sampleRate));
  for (const { at, lasts, pitches, fades } of notes) {
    const first = Math.round(at * sampleRate);
    const count = Math.round(lasts * sampleRate);
    for (let index = 0; index < count; index++) {
      const time = index / sampleRate;
      const edges = Math.min(1, time / rise, (lasts - time) / rise);
      const strength = edges * (fades ? Math.exp((-4 * time) / lasts) : 1);
      const wave = pitches.reduce((sum, pitch) => sum + Math.sin(2 * Math.PI * pitch * time), 0);
      const here = first + index;
      samples[here] = (samples[here] ?? 0) + (strength * wave) / pitches.length;
    }
  }
  const loudest = samples.reduce((most, sample) => Math.max(most, Math.abs(sample)), 0);
  return samples.map((sample) => (sample / loudest) * volume);
}
