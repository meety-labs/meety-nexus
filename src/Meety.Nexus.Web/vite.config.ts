/// <reference types="vitest/config" />
import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import { readFileSync } from 'node:fs';

// The container image hands out the production build. In development, `npm run dev` passes server paths
// on to the server.
const server = process.env.NEXUS_SERVER_URL ?? 'http://127.0.0.1:8090';

/** The web client belongs to the release of Nexus that hands it out. */
function nexusVersion() {
  const props = readFileSync(new URL('../Directory.Build.props', import.meta.url), 'utf8');
  const prefix = /<VersionPrefix>([^<]+)<\/VersionPrefix>/.exec(props)?.[1] ?? '0.0.0';
  const suffix = /<VersionSuffix>([^<]*)<\/VersionSuffix>/.exec(props)?.[1];
  return suffix ? `${prefix}-${suffix}` : prefix;
}

export default defineConfig({
  plugins: [react()],
  define: { __NEXUS_VERSION__: JSON.stringify(nexusVersion()) },
  build: {
    outDir: 'dist',
    emptyOutDir: true,
    sourcemap: false,
    // Fonts stay files: the server allows no font inside a style sheet.
    assetsInlineLimit: 0,
  },
  server: {
    host: '127.0.0.1',
    port: 5183,
    strictPort: true,
    proxy: { '/api': server, '/health': server, '/version': server, '/.well-known': server },
  },
  test: {
    environment: 'jsdom',
    globals: true,
    setupFiles: ['./src/test/setup.ts'],
    restoreMocks: true,
    // For the test that a long event stream keeps no memory: it measures after garbage collection.
    execArgv: ['--expose-gc'],
  },
});
