import { spawn } from 'node:child_process';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { extname, join, normalize } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('..', import.meta.url));
const { name, files } = JSON.parse(await readFile(join(root, 'package.json'), 'utf8'));
const port = Number(process.env.PORT ?? 7777);
const prefix = `/npm/${name}`;
const types = {
  '.js': 'text/javascript; charset=utf-8', '.json': 'application/json; charset=utf-8', '.css': 'text/css; charset=utf-8',
  '': 'text/plain; charset=utf-8', '.ts': 'text/plain; charset=utf-8', '.map': 'application/json; charset=utf-8', '.woff2': 'font/woff2', '.woff': 'font/woff', '.png': 'image/png'
};

function published(path) {
  if (!path.startsWith(prefix + '@') && !path.startsWith(prefix + '/')) return null;
  const file = normalize(path.slice(prefix.length).replace(/^@[^/]*/, '')).replace(/^[\\/]+/, '');
  return ['package.json', ...files].some((top) => file === top || file.startsWith(top + '/') || file.startsWith(top + '\\')) ? file : null;
}

spawn(process.execPath, [join(root, 'node_modules/typescript/bin/tsc'), '--watch', '--preserveWatchOutput'], { cwd: root, stdio: 'inherit' });

createServer(async (request, response) => {
  const file = published(decodeURIComponent(new URL(request.url, 'http://localhost').pathname));
  const headers = { 'Access-Control-Allow-Origin': '*', 'Cache-Control': 'no-store' };
  try {
    if (!file) throw new Error();
    const body = await readFile(join(root, file));
    response.writeHead(200, { ...headers, 'Content-Type': types[extname(file)] ?? 'application/octet-stream' }).end(body);
  } catch {
    response.writeHead(404, headers).end();
  }
}).listen(port, () => console.log(`Login JS, as jsDelivr serves it: http://localhost:${port}${prefix}@latest/dist/index.js`));
