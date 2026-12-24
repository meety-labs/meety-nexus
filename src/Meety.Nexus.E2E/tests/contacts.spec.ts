import { expect, test } from '@playwright/test';
import { inMeeting, opens } from './meeting';
import { goTo, press, signedIn } from './people';

// Two people who have saved each other: whether the other one is connected, their picture, and a
// meeting without a call.
const codes = (process.env.NEXUS_E2E_CONTACT_CODES ?? '').split(' ');
const [name, otherName] = ['stack-check-mate', 'stack-check-pal'] as const;

/** A red picture, wider than high. */
const picture = `<svg xmlns="http://www.w3.org/2000/svg" width="600" height="300"><path fill="#c00" d="M0 0h600v300H0z"/></svg>`;

test('Contacts see each other, and one of them creates a meeting', async ({ browser }) => {
  test.setTimeout(120_000);
  expect(codes, 'NEXUS_E2E_CONTACT_CODES').toHaveLength(2);
  const me = await signedIn(browser, codes[0] ?? '');
  const other = await signedIn(browser, codes[1] ?? '');
  const row = (of: typeof me, who: string) => of.getByRole('button', { name: who, exact: true });
  const save = async (page: typeof me, who: string, saved = true) => {
    await page.getByLabel('Find people').fill(who);
    await row(page, who).click();
    const star = page.getByRole('button', { name: `${who} in my list` });
    await expect(star).toBeEnabled();
    if ((await star.getAttribute('aria-pressed')) !== `${saved}`) await star.click();
    await expect(star).toHaveAttribute('aria-pressed', `${saved}`);
    await page.getByLabel('Find people').fill('');
  };

  // One-sided, nobody learns anything. An earlier run may have left both saved.
  await save(other, name, false);
  await save(me, otherName);
  await expect(row(me, otherName)).toBeVisible();
  await me.waitForTimeout(2_000);
  await expect(row(me, otherName)).not.toContainText('Connected');
  await save(other, name);
  await expect(row(me, otherName)).toContainText('Connected');
  await expect(row(other, name)).toContainText('Connected');

  // Hidden, and shown again.
  await goTo(other, 'Settings');
  const shows = other.getByRole('switch', { name: 'Show when I am connected' });
  await shows.click();
  await expect(shows).not.toBeChecked();
  await expect(row(me, otherName)).not.toContainText('Connected');
  await shows.click();
  await expect(row(me, otherName)).toContainText('Connected');

  // A picture is cut and encoded here, and appears at the other one.
  const png = await other.evaluate(async (svg) => {
    const image = new Image();
    image.src = `data:image/svg+xml,${encodeURIComponent(svg)}`;
    await image.decode();
    const canvas = document.createElement('canvas');
    canvas.width = 600;
    canvas.height = 300;
    canvas.getContext('2d')?.drawImage(image, 0, 0);
    return canvas.toDataURL('image/png').split(',')[1] ?? '';
  }, picture);
  await other.getByLabel('Picture file').setInputFiles({
    name: 'wide.png',
    mimeType: 'image/png',
    buffer: Buffer.from(png, 'base64'),
  });
  const shown = row(me, otherName).locator('img');
  await expect(shown).toBeVisible();
  await expect
    .poll(() => shown.evaluate((image: HTMLImageElement) => image.naturalWidth))
    .toBe(256);
  await press(other, 'Remove picture');
  await expect(shown).toHaveCount(0);

  // A meeting without a call: both enter with the link. Nobody is busy.
  await press(me, 'New meeting');
  const link = await me.getByRole('link', { name: 'Open', exact: true }).getAttribute('href');
  const opened = me.context().waitForEvent('page');
  await me.getByRole('link', { name: 'Open', exact: true }).click();
  const meeting = await inMeeting(await opened, name);
  const guest = await (await browser.newContext()).newPage();
  await guest.goto(link ?? '');
  await inMeeting(guest, 'guest');
  await expect(meeting).toHaveURL(link ?? '');
  await goTo(other, 'Contacts');
  const call = await opens(other, `Audio call to ${name}`);
  await expect(me.getByRole('button', { name: 'Decline' })).toBeVisible();
  await press(me, 'Decline');
  await call.close().catch(() => undefined);

  // Gone: told after a short while.
  await other.context().close();
  await expect(row(me, otherName)).not.toContainText('Connected', { timeout: 20_000 });
});
