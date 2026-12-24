import { expect, test } from '@playwright/test';
import { card, goTo, notifications, nexusUrl, press, signedIn, tones, tonesOf } from './people';
import { withHttps } from './https';

// Several tabs of one browser behave like one telephone. Runs in every browser.
const meetyUrl = process.env.NEXUS_E2E_MEETY_PUBLIC_URL ?? '';
const codes = (process.env.NEXUS_E2E_TAB_CODES ?? '').split(' ');

test('Three tabs ring once, and the meeting opens once', async ({ browser, browserName }) => {
  test.setTimeout(120_000);
  expect(codes, 'NEXUS_E2E_TAB_CODES').toHaveLength(6);
  const first = 2 * ['chromium', 'firefox', 'webkit'].indexOf(browserName);
  // WebKit keeps the sign-in only with HTTPS, also on this machine.
  const https = browserName === 'webkit' ? await withHttps(nexusUrl) : null;
  const url = https?.address ?? nexusUrl;
  // Without a sound device Firefox allows sound, but it never begins.
  const options = { url, pretendSound: browserName === 'firefox' };
  const caller = await signedIn(browser, codes[first] ?? '', { ignoreHTTPSErrors: true }, options);
  const recipient = await signedIn(
    browser,
    codes[first + 1] ?? '',
    { ignoreHTTPSErrors: true },
    options,
  );
  const context = recipient.context();

  const tabs = [recipient, await context.newPage(), await context.newPage()];
  for (const tab of tabs.slice(1)) {
    await tab.goto(url);
    await expect(tab.getByText('Connected', { exact: true })).toBeVisible();
    await tab.getByRole('heading', { name: 'Meety Nexus' }).click(); // Now it may play.
  }
  await goTo(recipient, 'Devices');
  const devices = recipient.getByRole('region', { name: 'My devices' });
  await expect(devices.getByRole('listitem').filter({ hasText: 'This device' })).toHaveCount(1);

  // All tabs show the call, and one of them rings.
  await caller.getByLabel('Find people').fill(`check-${browserName}-recip`);
  const callerPage = caller.context().waitForEvent('page');
  await press(caller, `Audio call to stack-check-${browserName}-recipient`);
  await callerPage;
  for (const tab of tabs) {
    await expect(card(tab, 'Audio').getByRole('status')).toHaveText('Incoming call');
  }
  const once = async () => {
    await expect.poll(() => tones(recipient)).toBe(1);
    await expect.poll(() => notifications(recipient)).toBe(1);
    await caller.waitForTimeout(500);
    expect([await tones(recipient), await notifications(recipient)]).toEqual([1, 1]);
  };
  await once();

  // Without that tab another one goes on.
  const ringing = await Promise.all(tabs.map(tonesOf));
  await tabs.splice(ringing.indexOf(1), 1)[0]?.close();
  const [tab, other] = tabs;
  if (!tab || !other) throw new Error('Two tabs are left.');
  await expect.poll(() => tones(tab)).toBe(1);
  await once();

  // Answering in one ends it in both. Only the click opens the meeting.
  const opened = context.waitForEvent('page');
  await press(other, 'Accept');
  await expect.poll(() => tones(tab)).toBe(0);
  await expect.poll(() => notifications(tab)).toBe(0);
  await expect(tab.getByRole('button', { name: 'Accept' })).toHaveCount(0);
  await (await opened).waitForURL((address) => address.origin === new URL(meetyUrl).origin);
  expect(context.pages()).toHaveLength(3);

  await press(tab, 'End call');
  await expect(card(other, 'Audio').getByRole('status')).toHaveText('Call ended');
  https?.close();
});
