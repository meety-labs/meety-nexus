import { browserInstaller } from './install';

const chrome =
  'Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36';
const iphone =
  'Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Mobile/15E148 Safari/604.1';
const firefox = 'Mozilla/5.0 (X11; Linux x86_64; rv:133.0) Gecko/20100101 Firefox/133.0';
const android =
  'Mozilla/5.0 (Linux; Android 15; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Mobile Safari/537.36';

function place(userAgent: string, standalone = false) {
  const target = new EventTarget();
  const window = {
    addEventListener: target.addEventListener.bind(target),
    matchMedia: (query: string) =>
      ({ matches: standalone && query.includes('standalone') }) as MediaQueryList,
  };
  return {
    target,
    installer: browserInstaller({ window, navigator: { userAgent, maxTouchPoints: 0 } }),
  };
}

function offer(outcome: 'accepted' | 'dismissed') {
  const event = Object.assign(new Event('beforeinstallprompt', { cancelable: true }), {
    prompt: vi.fn(() => Promise.resolve()),
    userChoice: Promise.resolve({ outcome }),
  });
  return event;
}

test('says how each browser installs Nexus, and whether the desktop program fits', () => {
  expect(place(chrome).installer.state()).toBe('menu');
  expect(place(chrome).installer.computer).toBe(true);
  expect(place(iphone).installer.state()).toBe('homeScreen');
  expect(place(iphone).installer.computer).toBe(false);
  expect(place(android).installer.computer).toBe(false);
  expect(place(firefox).installer.state()).toBe('none');
  expect(place(chrome, true).installer.state()).toBe('installed');
});

test('keeps the offer of the browser for a click, uses it once, and follows the installation', async () => {
  const { target, installer } = place(chrome);
  const changed = vi.fn();
  installer.onChange(changed);
  const event = offer('accepted');
  target.dispatchEvent(event);
  expect(event.defaultPrevented).toBe(true); // No banner of its own.
  expect(installer.state()).toBe('offered');
  expect(changed).toHaveBeenCalledTimes(1);

  await expect(installer.install()).resolves.toBe(true);
  expect(event.prompt).toHaveBeenCalledTimes(1);
  await expect(installer.install()).resolves.toBe(false); // Once.

  target.dispatchEvent(new Event('appinstalled'));
  expect(installer.state()).toBe('installed');
});

test('a refusal leaves the way through the menu', async () => {
  const { target, installer } = place(chrome);
  target.dispatchEvent(offer('dismissed'));
  await expect(installer.install()).resolves.toBe(false);
  expect(installer.state()).toBe('menu');
});
