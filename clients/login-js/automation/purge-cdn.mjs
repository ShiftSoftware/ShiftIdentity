import { readdir, readFile } from 'node:fs/promises';

const root = new URL('../', import.meta.url);
const { name } = JSON.parse(await readFile(new URL('package.json', root), 'utf-8'));
const files = (await readdir(new URL('dist/', root), { recursive: true })).filter((file) => file.endsWith('.js')).map((file) => file.replaceAll('\\', '/'));

if (!files.includes('index.js')) {
  console.error('dist/index.js is missing; run npm run build first.');
  process.exit(1);
}

const urls = [
  `https://purge.jsdelivr.net/npm/${name}@latest`,
  ...files.map((file) => `https://purge.jsdelivr.net/npm/${name}@latest/dist/${file}`)
];

const results = await Promise.all(urls.map(async (url) => {
  try {
    return { url, status: (await fetch(url)).status };
  } catch (error) {
    return { url, status: String(error) };
  }
}));

for (const { url, status } of results) console.log(`${status === 200 ? 'Purged' : 'Failed'}: ${url} (${status})`);
if (results.some(({ status }) => status !== 200)) process.exit(1);
