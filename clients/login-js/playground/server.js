import { createServer, request as forward } from 'node:http';
import { readFile } from 'node:fs/promises';
import { extname, join, normalize } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('..', import.meta.url));
const port = Number(process.env.PORT ?? 5300);
const types = { '.html': 'text/html; charset=utf-8', '.js': 'text/javascript; charset=utf-8', '.css': 'text/css; charset=utf-8', '.json': 'application/json; charset=utf-8', '.woff2': 'font/woff2', '.png': 'image/png' };
const served = /^\/(dist|playground|docs|fonts|images|test\/fixtures)\//;
const pages = { '/': 'index', '/Auth/Token': 'index', '/signed-in': 'index', '/auth-pages': 'auth-pages', '/pages': 'pages' };

// With an Identity address, the playground passes every path it does not serve to that Identity, so the page and
// Identity share one origin and an Identity without CORS for the playground, like ShiftIdentity.DevHost, still works.
export function playground(identity) {
  return createServer(async (request, response) => {
    const path = new URL(request.url, 'http://localhost').pathname;
    const own = path in pages || served.test(path);
    if (identity && !own) return proxy(identity, request, response);
    const file = path in pages ? 'playground/' + pages[path] + '.html' : normalize(path).replace(/^[\\/]+/, '');
    if (!served.test('/' + file.replaceAll('\\', '/'))) {
      response.writeHead(404).end();
      return;
    }
    try {
      const body = await readFile(join(root, file));
      response.writeHead(200, { 'Content-Type': types[extname(file)] ?? 'application/octet-stream' }).end(body);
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
  playground(process.env.LOGINJS_IDENTITY_URL).listen(port, () => console.log(`Login JS playground: http://localhost:${port}`));
}
