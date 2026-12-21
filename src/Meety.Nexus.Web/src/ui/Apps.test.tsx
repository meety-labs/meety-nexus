import { fireEvent, render, screen } from '@testing-library/react';
import { Apps, desktopDownloads, type AppInstaller } from './Apps';

function installer(state: ReturnType<AppInstaller['state']>, computer = true): AppInstaller {
  return {
    computer,
    state: () => state,
    onChange: () => () => undefined,
    install: vi.fn(() => Promise.resolve(true)),
  };
}

test('offers to install Nexus and the desktop program on a computer', () => {
  const offered = installer('offered');
  render(<Apps installer={offered} />);
  fireEvent.click(screen.getByRole('button', { name: 'Install' }));
  expect(offered.install).toHaveBeenCalled();
  expect(screen.getByRole('link', { name: 'Download' })).toHaveAttribute('href', desktopDownloads);
  expect(screen.getByText('How calls reach you')).toBeInTheDocument();
});

test('on an iPhone it explains the Home Screen, and the desktop program is not offered', () => {
  render(<Apps installer={installer('homeScreen', false)} />);
  expect(screen.getByText('Share, then Add to Home Screen.')).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Install' })).toBeNull();
  expect(screen.queryByRole('link', { name: 'Download' })).toBeNull();
  expect(screen.getByText(/only from the Home Screen/)).toBeInTheDocument();
});

test('an installed Nexus says so', () => {
  render(<Apps installer={installer('installed')} />);
  expect(screen.getByText('Nexus runs as an app here.')).toBeInTheDocument();
});
