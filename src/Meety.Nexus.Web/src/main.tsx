import '@fontsource-variable/manrope';
import '@meety-labs/ui/styles.css';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { Client } from './app';
import { browser } from './platform/browser';
import { browserInstaller } from './platform/install';
import { Api } from './protocol';
import { App } from './ui/App';
import { Apps } from './ui/Apps';
import './ui/styles.css';

const root = document.getElementById('root');
if (!root) {
  throw new Error('Missing #root element');
}

// Before anything waits: the browser offers to install the app only once, early.
const installer = browserInstaller({ window, navigator });

createRoot(root).render(
  <StrictMode>
    <App
      client={new Client(new Api({ client: `web/${__NEXUS_VERSION__}` }), browser)}
      extraSettings={<Apps installer={installer} />}
    />
  </StrictMode>,
);
