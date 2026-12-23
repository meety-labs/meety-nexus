// Packs the communication client as `@meety-labs/nexus-client` for other programs, such as a desktop
// client: `core` (no React, nothing of the page), `browser` (sound and notifications in a browser
// engine) and `views` (the pages, with `views.css`).
//
// Usage: node scripts/pack-client.mjs [--check]
//   writes package-out/meety-labs-nexus-client-<version>.tgz and its SHA-256 beside it
//   (`<file>.sha256`, the format of `sha256sum -c`), and prints the SHA-256.
//   --check  builds and checks the boundaries without packing.
import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { cpSync, mkdirSync, readFileSync, readdirSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const web = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const repository = resolve(web, '../..');
const build = join(web, 'package-build');
const out = join(web, 'package-out');
const check = process.argv.includes('--check');

const options = { cwd: web, stdio: ['ignore', 'pipe', 'inherit'] };
// Through Node, not npx: that is a .cmd file on Windows, which needs a shell.
const run = (tool, args) =>
  execFileSync(process.execPath, [`node_modules/${tool}`, ...args], options).toString();
/** `npm` has no such file beside the project. The arguments are paths below `web`, without spaces. */
const npm = (args) =>
  execFileSync('npm', args, { ...options, shell: process.platform === 'win32' }).toString();

/** The version of Nexus: the package belongs to the release that contains it. */
function version() {
  const props = readFileSync(join(repository, 'src/Directory.Build.props'), 'utf8');
  const prefix = /<VersionPrefix>([^<]+)<\/VersionPrefix>/.exec(props)?.[1];
  const suffix = /<VersionSuffix>([^<]*)<\/VersionSuffix>/.exec(props)?.[1];
  if (!prefix) throw new Error('No VersionPrefix in src/Directory.Build.props');
  return suffix ? `${prefix}-${suffix}` : prefix;
}

/** Every module that a built file imports, by its specifier. */
function importsOf(file) {
  const text = readFileSync(file, 'utf8');
  const found = new Set();
  for (const pattern of [
    /\b(?:import|export)\b[^'"]*?\bfrom\s*["']([^"']+)["']/g,
    /\bimport\s*["']([^"']+)["']/g,
    /\bimport\(\s*["']([^"']+)["']\s*\)/g,
  ]) {
    for (const match of text.matchAll(pattern)) found.add(match[1]);
  }
  return [...found];
}

/** `core` and `browser` may import only their own files; `views` also the named packages. */
function checkBoundaries(dist) {
  const allowed = {
    'core.js': [],
    'browser.js': [],
    'views.js': ['react', 'react/jsx-runtime', '@meety-labs/ui', 'lucide-react', 'uqr'],
  };
  const problems = [];
  const visit = (entry, file, seen) => {
    if (seen.has(file)) return;
    seen.add(file);
    for (const specifier of importsOf(join(dist, file))) {
      if (specifier.startsWith('./')) visit(entry, specifier.slice(2), seen);
      else if (!allowed[entry].includes(specifier)) problems.push(`${entry} imports ${specifier}`);
    }
  };
  for (const entry of Object.keys(allowed)) visit(entry, entry, new Set());
  if (problems.length > 0) {
    throw new Error(`The package crosses its boundaries:\n  ${problems.join('\n  ')}`);
  }
}

rmSync(build, { recursive: true, force: true });
run('vite/bin/vite.js', ['build', '-c', 'vite.package.config.ts', '--logLevel', 'warn']);
run('typescript/bin/tsc', ['-p', 'tsconfig.package.json']);
checkBoundaries(join(build, 'dist'));

const own = JSON.parse(readFileSync(join(web, 'package.json'), 'utf8'));
const lock = JSON.parse(readFileSync(join(web, 'package-lock.json'), 'utf8'));
const exact = (name) => lock.packages[`node_modules/${name}`].version;
const types = (entry) => `./types/package/${entry}.d.ts`;
const manifest = {
  name: '@meety-labs/nexus-client',
  version: version(),
  description:
    'The communication client of Meety Nexus for other programs: core, browser parts and views.',
  license: 'MIT',
  repository: { type: 'git', url: 'git+https://github.com/russlank/meety-nexus.git' },
  type: 'module',
  sideEffects: ['*.css', './dist/views.js'],
  exports: {
    './core': { types: types('core'), default: './dist/core.js' },
    './browser': { types: types('browser'), default: './dist/browser.js' },
    './views': { types: types('views'), default: './dist/views.js' },
    './views.css': './dist/views.css',
    // The Client API of this release, so that a program can check what it passes on.
    './openapi.json': './openapi.json',
    // What each command on a call does, by state and role.
    './call-states.json': './call-states.json',
    // The shape of the discovery document, format 1.
    './discovery-v1.schema.json': './discovery-v1.schema.json',
    './package.json': './package.json',
  },
  files: [
    'dist',
    'types',
    'openapi.json',
    'call-states.json',
    'discovery-v1.schema.json',
    'LICENSE',
    'README.md',
  ],
  // The program brings React and the library, so that there is one of each.
  peerDependencies: {
    react: own.dependencies.react,
    'react-dom': own.dependencies['react-dom'],
    '@meety-labs/ui': exact('@meety-labs/ui'),
  },
  dependencies: { 'lucide-react': exact('lucide-react'), uqr: exact('uqr') },
};

if (check) {
  console.log(`ok    ${manifest.name} ${manifest.version}: boundaries kept`);
  process.exit(0);
}

const staging = join(build, 'package');
mkdirSync(staging, { recursive: true });
cpSync(join(build, 'dist'), join(staging, 'dist'), { recursive: true });
cpSync(join(build, 'types'), join(staging, 'types'), { recursive: true });
cpSync(join(repository, 'LICENSE'), join(staging, 'LICENSE'));
cpSync(join(repository, 'doc/api/client-openapi-v1.json'), join(staging, 'openapi.json'));
cpSync(join(repository, 'doc/api/call-states.json'), join(staging, 'call-states.json'));
cpSync(
  join(repository, 'doc/api/discovery-v1.schema.json'),
  join(staging, 'discovery-v1.schema.json'),
);
writeFileSync(join(staging, 'package.json'), `${JSON.stringify(manifest, null, 2)}\n`);
writeFileSync(
  join(staging, 'README.md'),
  `# ${manifest.name}\n\nThe communication client of Meety Nexus ${manifest.version}, for programs that show it in ` +
    'their own window. Built from the web client of Nexus; see its repository for the Client API.\n\n' +
    '- `core`: `Client`, `Api` and the types. No React, nothing of the page.\n' +
    '- `browser`: `BrowserSound`, `BrowserNotifications` for a browser engine.\n' +
    '- `views`: `App` and the theme. Import `@meety-labs/ui/styles.css` and `views.css` too.\n' +
    '- `openapi.json`: the description of the Client API of this release.\n' +
    '- `call-states.json`: what each command on a call does, by state and role.\n' +
    '- `discovery-v1.schema.json`: the shape of `/.well-known/meety-nexus`, format 1.\n',
);
mkdirSync(out, { recursive: true });
for (const old of readdirSync(out)) rmSync(join(out, old));
const name = npm([
  'pack',
  '--silent',
  '--pack-destination',
  'package-out',
  './package-build/package',
])
  .trim()
  .split('\n')
  .at(-1);
const hash = createHash('sha256')
  .update(readFileSync(join(out, name)))
  .digest('hex');
writeFileSync(join(out, `${name}.sha256`), `${hash}  ${name}\n`);
console.log(`${join('package-out', name)}  sha256 ${hash}`);
