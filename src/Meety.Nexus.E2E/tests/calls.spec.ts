import { expect, test } from '@playwright/test';
import { becomesMeeting, heard, inMeeting, meetyUrl, moving, opens } from './meeting';
import { card, goTo, history, nexusUrl, press, signedIn, tones, type Watched } from './people';

// The whole path: two people sign in, one finds and calls the other, and both hear and see each
// other in the meeting.
const codes = (process.env.NEXUS_E2E_CALL_CODES ?? '').split(' ');
const callerName = 'stack-check-caller';
const recipientName = 'stack-check-recipient';

test('Two people call each other and are connected at once', async ({ browser }) => {
  test.setTimeout(180_000);
  expect(codes, 'NEXUS_E2E_CALL_CODES').toHaveLength(2);
  expect(meetyUrl, 'NEXUS_E2E_MEETY_PUBLIC_URL').not.toBe('');
  const caller = await signedIn(browser, codes[0] ?? '');
  const recipient = await signedIn(browser, codes[1] ?? '');

  // A call that an interrupted run has left behind.
  const field = caller.getByLabel('Find people');
  const left = caller.getByRole('button', { name: /^(End call|Cancel)$/ });
  await expect(field.or(left)).toBeVisible();
  if (await left.isVisible()) {
    await left.click();
    await expect(field).toBeVisible();
  }

  // Longer than a client waits in silence: the heartbeats arrive through the development server.
  await caller.waitForTimeout(13_000);
  await expect(caller.getByText('Connected', { exact: true })).toBeVisible();

  // An interrupted run may have left the sound off, and missed calls.
  const sound = recipient.getByRole('switch', { name: 'Sound for incoming calls' });
  await goTo(recipient, 'Settings');
  await sound.check();
  await goTo(recipient, 'History');
  if (await recipient.getByRole('button', { name: 'Clear history' }).isVisible()) {
    await press(recipient, 'Clear history');
    await press(recipient, 'Clear');
    await expect(history(recipient).getByRole('listitem')).toHaveCount(0);
  }

  // The caller sees the difference between "not reached yet" and "it rings".
  let report = () => undefined as void;
  const held = new Promise<void>((resolve) => (report = resolve));
  await recipient.context().route('**/ringing', async (route) => {
    await held;
    await route.continue();
  });
  // A second tab that may play as well.
  const tab = await recipient.context().newPage();
  await tab.goto(nexusUrl);
  await tab.getByRole('heading', { name: 'Meety Nexus' }).click();
  await expect(tab.getByText('Connected', { exact: true })).toBeVisible();

  await caller.getByLabel('Find people').fill('check-recip');
  const callerPage = await opens(caller, `Video call to ${recipientName}`);
  await expect(card(recipient).getByRole('heading')).toHaveText(callerName);
  await expect(recipient).toHaveTitle(`${callerName} is calling`);
  await caller.waitForTimeout(1_000);
  await expect(card(caller).getByRole('status')).toHaveText('Connecting…');
  expect(await tones(caller)).toBe(0);
  report();
  await expect(card(caller).getByRole('status')).toHaveText('Ringing…');
  await expect(card(callerPage).getByRole('status')).toHaveText('Ringing…');

  // Both hear it, from one tab each. The called person can mute it and still answer.
  for (const person of [caller, recipient]) {
    await expect.poll(() => tones(person)).toBe(1);
    await person.waitForTimeout(500);
    expect(await tones(person)).toBe(1);
  }
  await press(tab, 'Mute');
  await expect.poll(() => tones(recipient)).toBe(0);
  await expect(card(recipient).getByRole('button')).toHaveText(['Accept', 'Decline']);
  expect(await tones(caller)).toBe(1);
  await tab.close();

  const recipientPage = await opens(recipient, 'Accept');
  await expect.poll(() => tones(caller)).toBe(0);
  const meetings = [
    await inMeeting(callerPage, 'Alice'),
    await inMeeting(recipientPage, 'Bob'),
  ] as const;
  // Each device has a link of its own to the same page.
  for (const meeting of meetings) expect(new URL(meeting.url()).pathname).toBe('/join');
  expect(meetings[0].url()).not.toBe(meetings[1].url());
  for (const meeting of meetings) {
    await expect.poll(() => heard(meeting), { timeout: 20_000 }).toBeGreaterThan(0.01);
    await expect.poll(() => moving(meeting), { timeout: 20_000 }).toBeGreaterThanOrEqual(2);
  }

  // The measurement tells sound from silence. Pressed by keyboard, because the controls hide from a
  // mouse that is not near them.
  await meetings[0].getByRole('button', { name: 'Microphone: on' }).press('Enter');
  await expect.poll(() => heard(meetings[1]), { timeout: 20_000 }).toBeLessThan(0.001);

  // Ending the call ends the meeting for both.
  await press(caller, 'End call');
  await expect(card(recipient).getByRole('status')).toHaveText('Call ended');

  // The browsers are known to Meety now: an audio call connects without any question.
  await Promise.all(meetings.map((meeting) => meeting.close()));
  await press(caller, 'Close');
  await caller.getByLabel('Find people').fill('check-recip');
  const callerTalk = await opens(caller, `Audio call to ${recipientName}`);
  await expect(card(recipient, 'Audio').getByRole('status')).toHaveText('Incoming call');
  const recipientTalk = await opens(recipient, 'Accept');
  for (const talk of [callerTalk, recipientTalk]) {
    await becomesMeeting(talk);
    await expect.poll(() => heard(talk), { timeout: 20_000 }).toBeGreaterThan(0.01);
    await expect(talk.getByRole('button', { name: 'Camera: off' })).toBeAttached();
    expect(await moving(talk)).toBe(0);
  }
  await press(recipient, 'End call');
  await expect(card(caller, 'Audio').getByRole('status')).toHaveText('Call ended');

  // Without a meeting the caller's second page closes by itself.
  const inVain = await opens(caller, 'Call again');
  const closed = inVain.waitForEvent('close');
  await press(recipient, 'Decline');
  await closed;
  await expect(card(caller, 'Audio').getByRole('status')).toHaveText('Declined');
  await expect(history(recipient)).toContainText('You declined');

  // A missed call is in the history at once, and one click there calls back. Without the sound the
  // called person only sees it.
  const saved = () => recipient.waitForResponse((answer) => answer.url().endsWith('/settings'));
  const off = saved();
  await goTo(recipient, 'Settings');
  await sound.uncheck();
  expect((await off).status()).toBe(200);
  await goTo(recipient, 'History');
  await opens(caller, 'Call again');
  await expect(card(recipient, 'Audio').getByRole('status')).toHaveText('Incoming call');
  await expect.poll(() => tones(caller)).toBe(1);
  expect(await tones(recipient)).toBe(0);
  await press(caller, 'Cancel');
  // Not simply the first one: clocks of development machines jump, so calls of the same second can
  // change places.
  const missed = history(recipient).getByRole('listitem').filter({ hasText: 'New' });
  await expect(missed).toContainText(/^stack-check-caller New\s*Missed · Audio/);
  await history(recipient).getByRole('button', { name: 'Missed' }).click();
  await expect(missed).toContainText('Missed · Audio');
  const back = recipient.context().waitForEvent('page');
  await missed.getByRole('button', { name: /^Audio call to/ }).click();
  await back;
  await expect(card(caller, 'Audio').getByRole('heading')).toHaveText(recipientName);
  await press(caller, 'Decline');

  await goTo(recipient, 'Settings');
  await expect(sound).not.toBeChecked();
  const on = saved();
  await sound.check();
  expect((await on).status()).toBe(200);
  await goTo(recipient, 'History');

  // Everybody clears only the own history.
  await press(recipient, 'Clear history');
  await press(recipient, 'Clear');
  await expect(history(recipient)).toContainText('No missed calls');
  await history(recipient).getByRole('button', { name: 'All' }).click();
  await expect(history(recipient)).toContainText('No calls yet');
  await goTo(caller, 'History');
  await expect(history(caller)).toContainText('You declined');

  for (const nexus of [caller, recipient]) {
    expect(await nexus.evaluate(() => (window as Watched).deviceRequests ?? 0)).toBe(0);
  }
});
