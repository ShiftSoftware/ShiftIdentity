import { readdir, readFile } from 'node:fs/promises';

const root = new URL('../', import.meta.url);
const { name } = JSON.parse(await readFile(new URL('package.json', root), 'utf-8'));
// Every file a page loads from the package: the scripts, and the fonts and images of the auth pages.
async function hosted(folder, extensions) {
  const entries = await readdir(new URL(folder + '/', root), { recursive: true });
  return entries.map((file) => file.replaceAll('\\', '/')).filter((file) => extensions.some((extension) => file.endsWith(extension))).map((file) => folder + '/' + file);
}

const files = [...await hosted('dist', ['.js']), ...await hosted('fonts', ['.woff2']), ...await hosted('images', ['.png'])];

if (!files.includes('dist/index.js')) {
  console.error('dist/index.js is missing; run npm run build first.');
  process.exit(1);
}

const urls = [
  `https://purge.jsdelivr.net/npm/${name}@latest`,
  ...files.map((file) => `https://purge.jsdelivr.net/npm/${name}@latest/${file}`)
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
