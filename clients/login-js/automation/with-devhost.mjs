import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const [command, ...args] = process.argv.slice(2);
const PORT = 5105;
const PLAYGROUND = 'http://localhost:5300';

function run(env) {
  return new Promise((resolve) => spawn(command, args, { stdio: 'inherit', env }).on('exit', (code) => resolve(code ?? 1)));
}

if (process.env.LOGINJS_IDENTITY_URL) process.exit(await run(process.env));

const script = fileURLToPath(new URL('../../../eng/Start-DevHost.ps1', import.meta.url));
const shell = process.platform === 'win32' ? 'powershell' : 'pwsh';
const devHost = spawn(shell, ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', script, '-Port', String(PORT), '-AppOrigin', PLAYGROUND],
  { stdio: ['ignore', 'pipe', 'inherit'] });
const exited = new Promise((resolve) => devHost.on('exit', resolve));

const url = await new Promise((resolve, reject) => {
  let output = '';
  devHost.stdout.on('data', (chunk) => {
    output += chunk;
    const found = /DEVHOST_URL=(\S+)/.exec(output);
    if (found) resolve(found[1].replace(/\/+$/, ''));
  });
  exited.then(() => reject(new Error('ShiftIdentity.DevHost stopped before it started:\n' + output)));
});

let code = 1;
try {
  code = await run({ ...process.env, LOGINJS_IDENTITY_URL: url });
} finally {
  await fetch(url + '/dev/stop', { method: 'POST', headers: { Origin: url } }).catch(() => devHost.kill());
  await exited;
}
process.exit(code);
