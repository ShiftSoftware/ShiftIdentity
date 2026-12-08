import { createHmac, createHash, randomBytes } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { create } from '../../src/index.ts';

export const IDENTITY_URL = process.env.LOGINJS_IDENTITY_URL ?? 'http://localhost:5105';
export const USERNAME = process.env.LOGINJS_USERNAME ?? 'SuperUser';
export const PASSWORD = process.env.LOGINJS_PASSWORD ?? '1';
export const APP_ID = process.env.LOGINJS_APP_ID ?? 'loginjs-dev';
export const SQL_DATABASE = process.env.LOGINJS_SQL_DATABASE;

export function memoryStorage() {
  const items = new Map();
  return {
    getItem: (key) => (items.has(key) ? items.get(key) : null),
    setItem: (key, value) => items.set(key, String(value)),
    removeItem: (key) => items.delete(key),
    items
  };
}

export function liveClient(options = {}) {
  let offset = 0;
  const storage = options.storage ?? memoryStorage();
  const auth = create({ identityUrl: IDENTITY_URL, appId: APP_ID, storage, now: () => Date.now() + offset, navigate: () => {}, ...options });
  return { auth, storage, skip: (ms) => { offset += ms; } };
}

export async function api(path, body, token, scheme = 'Bearer') {
  const headers = { 'Content-Type': 'application/json' };
  if (token) headers.Authorization = scheme + ' ' + token;
  const response = await fetch(IDENTITY_URL + path, { method: body === undefined ? 'GET' : 'POST', headers, body: body === undefined ? undefined : JSON.stringify(body) });
  const text = await response.text();
  return { status: response.status, body: text ? JSON.parse(text) : null };
}

export function pkcePair() {
  const verifier = randomBytes(32).toString('base64url');
  return { verifier, challenge: createHash('sha256').update(verifier).digest('base64url') };
}

export function totp(secret, at = Date.now()) {
  const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
  let bits = '';
  for (const char of secret.replace(/=+$/, '').toUpperCase()) bits += alphabet.indexOf(char).toString(2).padStart(5, '0');
  const key = Buffer.from(bits.match(/.{8}/g).map((byte) => parseInt(byte, 2)));
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(Math.floor(at / 30000)));
  const hmac = createHmac('sha1', key).update(counter).digest();
  const offset = hmac[hmac.length - 1] & 15;
  return String((hmac.readUInt32BE(offset) & 0x7fffffff) % 1_000_000).padStart(6, '0');
}

export async function nextTotp(secret, used) {
  for (;;) {
    const code = totp(secret);
    if (code !== used) return code;
    await new Promise((resolve) => setTimeout(resolve, 1000));
  }
}

export function sql(query) {
  return execFileSync('sqlcmd', ['-S', '.\\SQLEXPRESS', '-E', '-C', '-b', '-I', '-d', SQL_DATABASE, '-Q', 'SET NOCOUNT ON; ' + query], { encoding: 'utf8' });
}

export async function identityToken() {
  const { verifier, challenge } = pkcePair();
  const login = await api('/api/identity/v2/login', { username: USERNAME, password: PASSWORD, codeChallenge: challenge });
  if (login.body?.kind !== 'session') throw new Error('Could not sign in as ' + USERNAME + ': ' + JSON.stringify(login.body));
  return { token: login.body.Session.Token, verifier };
}
