import { isAppleMobile } from './push';

/**
 * How Nexus can become an app of its own on this device:
 * `installed`: it runs as one now; `offered`: the browser offers to install it (Chrome, Edge, Android);
 * `homeScreen`: by Share, then Add to Home Screen (iPhone, iPad); `menu`: perhaps through the browser's
 * menu; `none`: this browser cannot.
 */
export type InstallState = 'installed' | 'offered' | 'homeScreen' | 'menu' | 'none';

export interface Installer {
  /** A computer, not a phone or tablet: the desktop program fits. */
  readonly computer: boolean;
  state(): InstallState;
  /** After the state has changed. Returns what stops listening. */
  onChange(listener: () => void): () => void;
  /** Call it directly in a click. Resolves with whether the person installed it. */
  install(): Promise<boolean>;
}

/** The part of the event that Chrome and Edge send; not in the standard library. */
interface InstallPrompt extends Event {
  prompt(): Promise<void>;
  readonly userChoice: Promise<{ outcome: 'accepted' | 'dismissed' }>;
}

interface Surroundings {
  window: Pick<Window, 'addEventListener' | 'matchMedia'>;
  navigator: Pick<Navigator, 'userAgent' | 'maxTouchPoints'> & { standalone?: boolean };
}

/** Listens from the start: the browser offers it once, early, long before somebody opens the settings. */
export function browserInstaller({ window, navigator }: Surroundings): Installer {
  let offer: InstallPrompt | null = null;
  let installed = false;
  const listeners = new Set<() => void>();
  const changed = () => listeners.forEach((listener) => listener());
  window.addEventListener('beforeinstallprompt', (event) => {
    event.preventDefault(); // The settings offer it; no banner of the browser.
    offer = event as InstallPrompt;
    changed();
  });
  window.addEventListener('appinstalled', () => {
    offer = null;
    installed = true;
    changed();
  });
  const appleMobile = isAppleMobile(navigator);
  const chromium = /Chrome\/|Edg\//.test(navigator.userAgent);

  return {
    computer: !appleMobile && !/Android|Mobile/.test(navigator.userAgent),
    state: () =>
      installed ||
      navigator.standalone === true ||
      window.matchMedia('(display-mode: standalone)').matches
        ? 'installed'
        : offer
          ? 'offered'
          : appleMobile
            ? 'homeScreen'
            : chromium
              ? 'menu'
              : 'none',
    onChange: (listener) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    install: async () => {
      const prompt = offer;
      if (!prompt) {
        return false;
      }
      offer = null; // It can be used once.
      await prompt.prompt();
      const { outcome } = await prompt.userChoice;
      changed();
      return outcome === 'accepted';
    },
  };
}
