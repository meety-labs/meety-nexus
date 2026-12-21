import { useSyncExternalStore } from 'react';
import { Button, ButtonLink, ItemRow, SectionHeading } from '@meety-labs/ui';

/** The releases of the desktop program. */
export const desktopDownloads = 'https://github.com/russlank/meety-nexus-desktop/releases/latest';

type InstallState = 'installed' | 'offered' | 'homeScreen' | 'menu' | 'none';

/** What the browser can do to make Nexus an app of its own (see `platform/install.ts`). */
export interface AppInstaller {
  readonly computer: boolean;
  state(): InstallState;
  onChange(listener: () => void): () => void;
  install(): Promise<boolean>;
}

const installTexts: Record<InstallState, string> = {
  installed: 'Nexus runs as an app here.',
  offered: 'With its own window and icon.',
  homeScreen: 'Share, then Add to Home Screen.',
  menu: 'In the browser’s menu: Install Meety Nexus.',
  none: 'Chrome and Edge can install it; this browser cannot.',
};

/**
 * Ways to have Nexus at hand: installed from the browser, or the desktop program. Only for Nexus in a
 * browser; the desktop program shows its own settings instead.
 */
export function Apps({ installer }: { installer: AppInstaller }) {
  const state = useSyncExternalStore(installer.onChange, installer.state);
  return (
    <section aria-labelledby="apps" className="apps">
      <SectionHeading id="apps">Apps</SectionHeading>
      <ItemRow
        title="Install Nexus"
        meta={installTexts[state]}
        trailing={
          state === 'offered' && (
            <Button
              // A refusal changes nothing; the state says what is still possible.
              onClick={() => void installer.install().catch(() => false)}
            >
              Install
            </Button>
          )
        }
      />
      {installer.computer && (
        <ItemRow
          title="Meety Nexus Desktop"
          meta="For Windows and Linux. It rings from the tray, also with its window closed."
          trailing={
            <ButtonLink href={desktopDownloads} target="_blank" rel="noreferrer">
              Download
            </ButtonLink>
          }
        />
      )}
      <details className="how-calls-reach-you">
        <summary>How calls reach you</summary>
        <ul>
          <li>In a browser, Nexus rings while its page is open, also in a background tab.</li>
          <li>
            With <strong>Notify me about calls on this device</strong> on, a closed Nexus shows
            calls as notifications. On iPhone and iPad this works only from the Home Screen.
          </li>
          <li>Allow notifications when the browser asks, and keep the sound of the device on.</li>
          <li>The desktop program rings while it runs, also from the tray.</li>
        </ul>
      </details>
    </section>
  );
}
