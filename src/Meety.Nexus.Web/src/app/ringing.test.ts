import { Api, type Call, type SettingsAnswer } from '../protocol';
import { call, FakeServer, settle } from '../test/fakeServer';
import { FakeBrowser, FakeNotifications, fakePlatform, FakeSound } from '../test/platform';
import { Noticed } from './noticed';
import { Notifier } from './notifier';
import type { Platform } from './platform';
import { Ringer } from './ringer';
import { Settings, type Ringing } from './settings';

beforeEach(() => void vi.useFakeTimers());
afterEach(() => void vi.useRealTimers());

const on: Ringing = { sound: true, tone: 'chime', messageSound: true, messageTone: 'pop' };
const at = (state: Call['state'], role: Call['role'] = 'recipient', left = 20_000): Call => {
  const { id, version, type, otherUser } = call('1', state, 1);
  const rest = {
    onThisDevice: false,
    failure: null,
    endReason: null,
    endsAt: performance.now() + left,
  };
  return { id, version, type, otherUser, state, role, ...rest };
};

describe('the ringer', () => {
  const page = (browser = new FakeBrowser(), rest: Partial<Platform> = {}) => {
    const sound = new FakeSound();
    const noticed = new Noticed();
    return { sound, noticed, ringer: new Ringer(fakePlatform(rest, sound, browser), noticed) };
  };

  test.each([
    ['recipient', 'connecting', 'chime'],
    ['recipient', 'ringing', 'chime'],
    ['recipient', 'provisioning', undefined],
    ['recipient', 'missed', undefined],
    ['caller', 'connecting', undefined],
    ['caller', 'ringing', 'waiting'],
    ['caller', 'provisioning', undefined],
  ] as const)('%s, %s: %s', async (role, state, tone) => {
    const { sound, ringer } = page();
    ringer.follow(at(state, role), on, null);
    await settle();
    expect(sound.playing).toEqual(tone ? [tone] : []);
  });

  test('goes on without a break, and ends with the call', async () => {
    const { sound, ringer } = page();
    const play = vi.spyOn(sound, 'play');
    ringer.follow(at('connecting'), on, null);
    await settle();
    ringer.follow(at('ringing'), on, null);
    await settle();
    expect(play).toHaveBeenCalledTimes(1);
    ringer.follow(null, on, null);
    expect(sound.playing).toEqual([]);
  });

  test('silence: for this call, by the settings, and until they are known', async () => {
    const { sound, ringer } = page();
    ringer.follow(at('ringing'), null, null);
    await settle();
    expect(sound.playing).toEqual([]);
    ringer.follow(at('ringing'), { ...on, sound: false }, null);
    await settle();
    expect(sound.playing).toEqual([]);
    ringer.follow(at('ringing'), on, 'another');
    await settle();
    expect(sound.playing).toEqual(['chime']);
    ringer.follow(at('ringing'), on, '1');
    expect(sound.playing).toEqual([]);

    // The setting is about incoming calls only.
    ringer.follow(at('ringing', 'caller'), { ...on, sound: false }, null);
    await settle();
    expect(sound.playing).toEqual(['waiting']);
  });

  test('one page rings, and another goes on when it is closed', async () => {
    const browser = new FakeBrowser();
    const [first, second, mute] = [page(browser), page(browser), page(browser)];
    mute.sound.ready = false;
    for (const { ringer } of [mute, first, second]) {
      ringer.follow(at('ringing'), on, null);
    }
    await settle();
    const playing = () => [mute, first, second].map(({ sound }) => sound.playing.length);
    expect(playing()).toEqual([0, 1, 0]); // One that may not play does not stand in the way.
    first.ringer.stop();
    await settle();
    expect(playing()).toEqual([0, 0, 1]);
    second.ringer.stop();
    await mute.sound.unlock();
    await settle();
    expect(playing()).toEqual([1, 0, 0]);
  });

  test('says when the call can be heard, and not before', async () => {
    const { sound, noticed, ringer } = page();
    sound.ready = false;
    const heard = vi.fn();
    void noticed.until('1', new AbortController().signal).then(heard);
    ringer.follow(at('connecting'), on, null);
    await settle();
    expect(heard).not.toHaveBeenCalled();
    await sound.unlock();
    await settle();
    expect(heard).toHaveBeenCalledOnce();
  });

  test('the page that becomes the meeting does not ring for somebody who has accepted', async () => {
    const { sound, ringer } = page(new FakeBrowser(), { becomesMeeting: true });
    ringer.follow(at('ringing'), on, null);
    await settle();
    expect(sound.playing).toEqual([]);
  });

  test('a call ends the preview of a tone', async () => {
    const { sound, ringer } = page();
    const play = vi.spyOn(sound, 'play');
    await ringer.preview('soft');
    expect(sound.once).toEqual(['soft']);
    ringer.follow(at('ringing'), on, null);
    expect(play.mock.calls[0]?.[1].aborted).toBe(true);
  });
});

describe('the notifier', () => {
  const page = (browser = new FakeBrowser(), rest: Partial<Platform> = {}) => {
    const notifications = new FakeNotifications();
    notifications.permission = 'granted';
    const sound = new FakeSound();
    const noticed = new Noticed();
    const platform = fakePlatform({ notifications, ...rest }, sound, browser);
    return { notifications, sound, noticed, notifier: new Notifier(platform, noticed) };
  };
  const name = at('ringing').otherUser.displayName;

  test('shows an incoming call until it is answered or over, and says so', async () => {
    const { notifications, noticed, notifier } = page();
    const show = vi.spyOn(notifications, 'show');
    const told = vi.fn();
    void noticed.until('1', new AbortController().signal).then(told);
    notifier.follow(at('connecting'), on, null);
    await settle();
    notifier.follow(at('ringing'), on, null);
    await settle();
    expect([notifications.shown, show.mock.calls.length]).toEqual([[name], 1]);
    expect(told).toHaveBeenCalledOnce();
    notifier.follow(at('provisioning'), on, null);
    expect(notifications.shown).toEqual([]);
  });

  test('shown only after the call has ended: not reported as noticed', async () => {
    const { notifications, noticed, notifier } = page();
    let shown!: (value: boolean) => void;
    vi.spyOn(notifications, 'show').mockReturnValue(new Promise((resolve) => (shown = resolve)));
    const told = vi.fn();
    void noticed.until('1', new AbortController().signal).then(told);
    notifier.follow(at('ringing'), on, null);
    await settle();
    notifier.follow(at('missed'), on, null);
    shown(true);
    await settle();
    expect(told).not.toHaveBeenCalled();
  });

  test('not for the own call, a call that the user knows of, or a page that becomes the meeting', async () => {
    const { notifications, notifier } = page();
    notifier.follow(at('ringing', 'caller'), on, null);
    await settle();
    notifier.follow(at('ringing'), on, '1');
    await settle();
    expect(notifications.shown).toEqual([]);
    const meeting = page(new FakeBrowser(), { becomesMeeting: true });
    meeting.notifier.follow(at('ringing'), on, null);
    await settle();
    expect(meeting.notifications.shown).toEqual([]);
  });

  test('one page shows it, and another goes on when it is closed', async () => {
    const browser = new FakeBrowser();
    const pages = [page(browser), page(browser)] as const;
    pages.forEach(({ notifier }) => notifier.follow(at('ringing'), on, null));
    await settle();
    const shown = () => pages.map(({ notifications }) => notifications.shown.length);
    expect(shown()).toEqual([1, 0]);
    pages[0].notifier.stop();
    await settle();
    expect(shown()).toEqual([0, 1]);
  });

  test('waits for the permission, and makes a sound only where the page may not', async () => {
    const { notifications, sound, notifier } = page();
    notifications.permission = 'default';
    sound.ready = false;
    notifier.follow(at('ringing'), on, null);
    await settle();
    expect(notifications.shown).toEqual([]);
    await notifications.ask();
    await settle();
    expect(notifications.shown).toEqual([`${name}!`]);
    notifier.stop();
    notifier.follow(at('ringing'), { ...on, sound: false }, null);
    await settle();
    expect(notifications.shown).toEqual([name]);
  });
});

describe('the settings', () => {
  let server: FakeServer;
  let settings: Settings;
  let shown: Ringing[];
  const last = () => shown.at(-1);

  beforeEach(() => {
    server = new FakeServer();
    shown = [];
    const api = new Api({ fetch: server.fetch });
    settings = new Settings(
      api,
      () => 0.5,
      (ringing) => shown.push(ringing),
    );
  });

  test('come from the server; what this version does not know falls back', async () => {
    server.settings = { version: 4, settings: { 'web.ringtone': 'from-the-future', other: 'x' } };
    settings.follow(4);
    await settle();
    expect(last()).toEqual({
      sound: true,
      tone: 'classic',
      messageSound: true,
      messageTone: 'pop',
    });
    server.settings = { version: 5, settings: { 'web.ringtone': 'soft', 'ring.sound': 'off' } };
    settings.follow(4);
    await settle();
    expect(shown).toHaveLength(1);
    settings.follow(5);
    await settle();
    expect(last()).toEqual({ sound: false, tone: 'soft', messageSound: true, messageTone: 'pop' });
  });

  test('a change counts at once and names only itself', async () => {
    settings.follow(0);
    await settle();
    const saved = settings.change({ tone: 'chime' });
    expect(last()).toEqual({ sound: true, tone: 'chime', messageSound: true, messageTone: 'pop' });
    await settle();
    expect(server.requests[0]?.content).toEqual({ settings: { 'web.ringtone': 'chime' } });
    server.settings = { version: 1, settings: { 'web.ringtone': 'chime' } };
    expect(await server.answer(server.settings)).toBe('/settings');
    await saved;
    settings.follow(1);
    await settle();
    expect(last()).toEqual({ sound: true, tone: 'chime', messageSound: true, messageTone: 'pop' });
  });

  test('quick changes are saved in their order, and nothing jumps back meanwhile', async () => {
    settings.follow(0);
    await settle();
    void settings.change({ tone: 'chime' });
    const saved = settings.change({ tone: 'soft' });
    await settle();
    expect(server.requests.map(({ content }) => content)).toEqual([
      { settings: { 'web.ringtone': 'chime' } },
    ]);
    settings.follow(1);
    await settle();
    expect(last()?.tone).toBe('soft');
    await server.answer({ version: 1, settings: { 'web.ringtone': 'chime' } });
    expect(last()?.tone).toBe('soft');
    expect(server.requests[0]?.content).toEqual({ settings: { 'web.ringtone': 'soft' } });
    server.settings = { version: 2, settings: { 'web.ringtone': 'soft' } };
    await server.answer(server.settings);
    await saved;
    expect(last()?.tone).toBe('soft');
  });

  test('an answer from before a change does not undo it', async () => {
    const api = new Api({ fetch: server.fetch });
    let arrives!: (answer: SettingsAnswer) => void;
    vi.spyOn(api, 'settings').mockReturnValue(new Promise((resolve) => (arrives = resolve)));
    settings = new Settings(
      api,
      () => 0.5,
      (ringing) => shown.push(ringing),
    );
    settings.follow(0);
    await settle();
    void settings.change({ tone: 'chime' });
    arrives({ version: 0, settings: {} });
    await settle();
    expect(last()?.tone).toBe('chime');
  });

  test('a change that cannot be saved is taken back', async () => {
    settings.follow(0);
    await settle();
    const refused = settings.change({ sound: false });
    await settle();
    await Promise.all([
      expect(refused).rejects.toMatchObject({ status: 503 }),
      server.answer({}, 503),
    ]);
    await settle();
    expect(last()?.sound).toBe(true);
  });

  test('those of the previous user are gone', async () => {
    settings.follow(0);
    await settle();
    void settings.change({ sound: false });
    settings.forget();
    settings.follow(0);
    await settle();
    expect(last()).toEqual({
      sound: true,
      tone: 'classic',
      messageSound: true,
      messageTone: 'pop',
    });
    expect(server.requests).toHaveLength(0);
  });
});
