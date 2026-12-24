import { spawn } from 'node:child_process';
import { expect, test, type APIRequestContext, type TestInfo } from '@playwright/test';
import { heard, inMeeting, meetyUrl, moving, opens } from './meeting';
import { card, nexusUrl, press, signedIn } from './people';

// The example client takes part in conversations itself, with a person in a browser and with another
// program. Neither side can tell the difference.
const [person = '', program = '', doorbell = ''] = (
  process.env.NEXUS_E2E_PROGRAM_CODES ?? ''
).split(' ');
const personName = 'stack-check-person';
const programName = 'stack-check-program';
const doorbellName = 'stack-check-doorbell';

async function token(request: APIRequestContext, code: string) {
  for (;;) {
    const answer = await request.post(`${nexusUrl}/api/v1/devices`, {
      data: { code, deviceName: 'Example' },
    });
    if (answer.ok()) return ((await answer.json()) as { token: string }).token;
    // The other tests have used up the attempts of this address.
    expect(answer.status()).toBe(429);
    await new Promise((resolve) =>
      setTimeout(resolve, 1_000 * Number(answer.headers()['retry-after'])),
    );
  }
}

/** Runs the example client, and returns what it has said until now. */
function example(info: TestInfo, device: string, ...command: string[]) {
  const child = spawn('python3', [process.env.NEXUS_E2E_EXAMPLE ?? '', ...command], {
    env: { ...process.env, NEXUS_URL: nexusUrl, NEXUS_TOKEN: device, PYTHONDONTWRITEBYTECODE: '1' },
  });
  let said = '';
  let errors = '';
  child.stdout.on('data', (text: Buffer) => (said += text.toString()));
  child.stderr.on('data', (text: Buffer) => (errors += text.toString()));
  const ended = new Promise<number | null>((resolve) =>
    child.on('exit', (code) => {
      if (code !== 0) void info.attach('example client', { body: said + errors });
      resolve(code);
    }),
  );
  return { said: () => said, ended };
}

let devices: { program: string; doorbell: string };
test.beforeAll(async ({ request }) => {
  test.setTimeout(120_000);
  devices = { program: await token(request, program), doorbell: await token(request, doorbell) };
});

test('The example client and a person in a browser talk, whoever calls', async ({
  browser,
  request,
}, info) => {
  test.setTimeout(240_000);
  const device = devices.program;
  const page = await signedIn(browser, person);

  // The person calls with video. The program answers and is heard.
  const answering = example(info, device, 'listen', '--talk', '120');
  await page.getByLabel('Find people').fill(programName);
  const meeting = await inMeeting(await opens(page, `Video call to ${programName}`), 'Person');
  await expect.poll(answering.said, { timeout: 40_000 }).toContain(`hears ${personName}`);
  expect(answering.said()).toContain(`${personName} calls (video)`);
  await expect.poll(() => heard(meeting), { timeout: 20_000 }).toBeGreaterThan(0.01);
  await expect.poll(() => moving(meeting)).toBe(1); // The own picture. The program has none.

  // Asking again, also ten times at once, disturbs nobody.
  const headers = { Authorization: `Bearer ${device}` };
  const now = (await (
    await request.get(`${nexusUrl}/api/v1/calls/current`, { headers })
  ).json()) as { current: { id: string } };
  const path = `${nexusUrl}/api/v1/calls/${now.current.id}`;
  const answers = await Promise.all(
    Array.from({ length: 10 }, () => request.post(`${path}/media-credentials`, { headers })),
  );
  expect(answers.map((answer) => answer.status())).toEqual(Array(10).fill(200));
  expect(await heard(meeting)).toBeGreaterThan(0.01);

  // The program learns from Nexus that the call is over, and leaves.
  await press(page, 'End call');
  expect(await answering.ended).toBe(0);
  expect(answering.said()).toMatch(/inside\n(.*\n)*ended: hungUp\nleft\n$/);
  await expect.poll(() => heard(meeting), { timeout: 20_000 }).toBeLessThan(0.001);
  const late = await request.post(`${path}/media-credentials`, { headers });
  expect(late.status()).toBe(409);
  await meeting.close();
  await press(page, 'Close');

  // The program calls, and hangs up after its time. The person is already known to Meety.
  const calling = example(info, device, 'call', personName, '--talk', '15');
  await expect(card(page, 'Audio').getByRole('heading')).toHaveText(programName);
  const talk = await opens(page, 'Accept');
  await talk.waitForURL((url) => url.origin === new URL(meetyUrl).origin);
  await expect.poll(() => heard(talk), { timeout: 20_000 }).toBeGreaterThan(0.01);
  expect(await calling.ended).toBe(0);
  expect(calling.said()).toMatch(new RegExp(`hears ${personName}\\n(.*\\n)*left\\n$`));
  await expect(card(page, 'Audio').getByRole('status')).toHaveText('Call ended');
  await page.context().close();
});

test('Two programs talk without a browser', async ({}, info) => {
  test.setTimeout(180_000);
  const listening = example(info, devices.program, 'listen', '--talk', '120');
  const ringing = example(info, devices.doorbell, 'call', programName, '--talk', '12');
  expect(await ringing.ended).toBe(0);
  expect(await listening.ended).toBe(0);
  expect(ringing.said()).toContain(`hears ${programName}`);
  expect(listening.said()).toContain(`hears ${doorbellName}`);
  expect(listening.said()).toMatch(/ended: hungUp\nleft\n$/);
});
