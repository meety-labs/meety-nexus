import { expect, type Page } from '@playwright/test';
import { press } from './people';

export const meetyUrl = process.env.NEXUS_E2E_MEETY_PUBLIC_URL ?? '';

/** Presses a button in Nexus that opens another page. */
export async function opens(nexus: Page, name: string) {
  const opened = nexus.context().waitForEvent('page');
  await press(nexus, name);
  return opened;
}

/** The opened page becomes the meeting by itself. */
export const becomesMeeting = (page: Page) =>
  page.waitForURL((url) => url.origin === new URL(meetyUrl).origin);

/** In the meeting: a call's link enters at once with the user's name. A meeting's common link asks
 * for a name once per browser, and may show the pre-join screen. */
export async function inMeeting(meeting: Page, name: string) {
  await becomesMeeting(meeting);
  const inside = meeting.getByRole('button', { name: 'Leave' });
  const asked = meeting.getByLabel('Your name');
  const ready = meeting.getByRole('button', { name: 'Join meeting' });
  await expect(inside.or(asked).or(ready).first()).toBeAttached({ timeout: 30_000 });
  if (await asked.isVisible()) {
    await asked.fill(name);
    await meeting.getByRole('button', { name: 'Continue' }).click();
    await expect(inside.or(ready).first()).toBeAttached();
  }
  if (await ready.isVisible()) await ready.click();
  await expect(inside).toBeAttached();
  expect(await meeting.evaluate(() => window.opener as unknown)).toBeNull();
  return meeting;
}

/** The loudest sample that arrives from the other side within two seconds. The simulated
 * microphone beeps once per second; silence is 0. */
export function heard(page: Page): Promise<number> {
  return page.evaluate(async () => {
    const streams = [...document.querySelectorAll('audio')]
      .map((element) => element.srcObject)
      .filter((source): source is MediaStream => source instanceof MediaStream);
    if (streams.length === 0) return 0;
    const context = new AudioContext();
    const analyser = context.createAnalyser();
    for (const stream of streams) context.createMediaStreamSource(stream).connect(analyser);
    const samples = new Float32Array(analyser.fftSize);
    let loudest = 0;
    const end = performance.now() + 2_000;
    while (performance.now() < end) {
      analyser.getFloatTimeDomainData(samples);
      for (const sample of samples) loudest = Math.max(loudest, Math.abs(sample));
      await new Promise((resolve) => setTimeout(resolve, 20));
    }
    await context.close();
    return loudest;
  });
}

/** How many pictures (own and foreign) move. */
export const moving = (page: Page): Promise<number> =>
  page.evaluate(async () => {
    const videos = [...document.querySelectorAll('video')];
    const frames = () => videos.map((video) => video.getVideoPlaybackQuality().totalVideoFrames);
    const before = frames();
    await new Promise((resolve) => setTimeout(resolve, 1_000));
    return frames().filter((count, index) => count > (before[index] ?? 0)).length;
  });
