import { cp, mkdir, readdir, rm } from 'node:fs/promises';
import { dirname, extname, join, relative, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { PAGES, TYPES } from './server.js';

const site = fileURLToPath(new URL('.', import.meta.url));
const pkg = fileURLToPath(new URL('..', import.meta.url));
const out = resolve(process.argv[2] ?? join(site, 'out'));

async function* files(folder) {
  for (const entry of await readdir(folder, { withFileTypes: true })) {
    const path = join(folder, entry.name);
    if (entry.isDirectory()) yield* files(path);
    else if (extname(entry.name) in TYPES) yield path;
  }
}

async function copy(from, to) {
  await mkdir(dirname(to), { recursive: true });
  await cp(from, to);
}

// The static copy keeps every address the dev server answers, so the pages need no change to run from any host.
await rm(out, { recursive: true, force: true });
for (const folder of ['assets', 'media', 'docs', 'playground']) {
  for await (const file of files(join(site, folder))) await copy(file, join(out, relative(site, file)));
}
for (const folder of ['dist', 'fonts', 'images']) {
  for await (const file of files(join(pkg, folder))) await copy(file, join(out, relative(pkg, file)));
}
await copy(join(pkg, 'test/fixtures/wire.json'), join(out, 'test/fixtures/wire.json'));
for (const [address, page] of Object.entries(PAGES)) {
  if (address.endsWith('/') && address !== '/') continue;
  await copy(join(site, page), join(out, address, 'index.html'));
}
console.log('Shift Login JS site written to ' + out);
