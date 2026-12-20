import { createServer, request as forward } from 'node:http';
import { readFile } from 'node:fs/promises';
import { extname, join, normalize } from 'node:path';
import { fileURLToPath } from 'node:url';

const site = fileURLToPath(new URL('.', import.meta.url));
const pkg = fileURLToPath(new URL('..', import.meta.url));
const port = Number(process.env.PORT ?? 5300);

export const TYPES = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.json': 'application/json; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.woff2': 'font/woff2',
  '.png': 'image/png',
  '.jpg': 'image/jpeg',
  '.mp4': 'video/mp4',
  '.vtt': 'text/vtt; charset=utf-8'
};

// Addresses without a file name, and the page each one opens.
export const PAGES = {
  '/': 'index.html',
  '/docs': 'docs/index.html',
  '/docs/': 'docs/index.html',
  '/playground': 'playground/index.html',
  '/playground/': 'playground/index.html',
  '/Auth/Token': 'playground/index.html',
  '/signed-in': 'playground/index.html',
  '/pages': 'playground/pages.html',
  '/auth-pages': 'playground/auth-pages.html'
};

// The site's own folders, and the package folders it reads the library, its fonts and the wire answers from.
export const SITE_FOLDERS = /^\/(assets|media|docs|playground)\//;
export const PACKAGE_FOLDERS = /^\/(dist|fonts|images|test\/fixtures)\//;

export function fileOf(path) {
  if (path in PAGES) return join(site, PAGES[path]);
  const clean = '/' + normalize(path).replace(/^[\\/]+/, '').replaceAll('\\', '/');
  if (!(extname(clean) in TYPES)) return null;
  if (SITE_FOLDERS.test(clean)) return join(site, clean);
  if (PACKAGE_FOLDERS.test(clean)) return join(pkg, clean);
  return null;
}

// With an Identity address, every path the site does not serve goes on to that Identity, so the playground and Identity
// share one origin and an Identity without CORS for the playground, like ShiftIdentity.DevHost, still works.
export function playground(identity) {
  return createServer(async (request, response) => {
    const path = new URL(request.url, 'http://localhost').pathname;
    const file = fileOf(path);
    if (identity && !file) return proxy(identity, request, response);
    if (!file) return response.writeHead(404).end();
    try {
      const body = await readFile(file);
      response.writeHead(200, { 'Content-Type': TYPES[extname(file)] ?? 'application/octet-stream' }).end(body);
    } catch {
      response.writeHead(404).end();
    }
  });
}

function proxy(identity, request, response) {
  const target = new URL(request.url, identity);
  const headers = { ...request.headers, host: target.host };
  if (headers.origin) headers.origin = target.origin;
  const upstream = forward(target, { method: request.method, headers }, (answer) => {
    const location = answer.headers.location;
    if (location?.startsWith(target.origin)) answer.headers.location = location.slice(target.origin.length) || '/';
    response.writeHead(answer.statusCode, answer.headers);
    answer.pipe(response);
  });
  upstream.on('error', () => response.writeHead(502).end());
  request.pipe(upstream);
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  playground(process.env.LOGINJS_IDENTITY_URL).listen(port, () => console.log(`Shift Login JS site: http://localhost:${port}`));
}
