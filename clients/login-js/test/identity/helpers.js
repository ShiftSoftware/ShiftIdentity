import { createHash, randomBytes } from 'node:crypto';
import { create } from '../../src/index.ts';
import { IdentityV2Routes } from '../../src/generated/identity.ts';
import { v2 } from '../../src/http.ts';
import { camelKeys } from '../../src/lib/casing.ts';

export const IDENTITY_URL = process.env.LOGINJS_IDENTITY_URL;
if (!IDENTITY_URL) throw new Error('Run these tests with npm run test:identity, which starts ShiftIdentity.DevHost.');
export const APP_ID = 'test-client';
export const APP_CALLBACK = 'https://client.invalid/callback/Auth/Token';
export const PLAIN = 'dev-plain';
export const MFA = 'dev-mfa';
export const CHANGE = 'dev-change';
export const { password: PASSWORD } = await devInfo();

export async function devInfo() {
  const response = await fetch(IDENTITY_URL + '/dev/info');
  if (!response.ok) throw new Error(IDENTITY_URL + ' is not ShiftIdentity.DevHost: /dev/info answered ' + response.status);
  return response.json();
}

export async function mfaCode(username) {
  return (await devInfo()).accounts.find((account) => account.username === username).code;
}

export function memoryStorage() {
  const items = new Map();
  return {
    getItem: (key) => (items.has(key) ? items.get(key) : null),
    setItem: (key, value) => items.set(key, String(value)),
    removeItem: (key) => items.delete(key),
    items
  };
}

// The DevHost refuses a POST from any origin but its own, and Node sends none.
const fetchAsDevHost = (url, init = {}) => fetch(url, { ...init, headers: { ...init.headers, Origin: IDENTITY_URL } });

export function liveClient(options = {}) {
  let offset = 0;
  const storage = options.storage ?? memoryStorage();
  const auth = create({ identityUrl: IDENTITY_URL, appId: APP_ID, storage, fetch: fetchAsDevHost, now: () => Date.now() + offset, navigate: () => {}, ...options });
  return { auth, storage, skip: (ms) => { offset += ms; } };
}

export async function api(path, body, token, scheme = 'Bearer') {
  const headers = { 'Content-Type': 'application/json' };
  if (token) headers.Authorization = scheme + ' ' + token;
  const response = await fetchAsDevHost(IDENTITY_URL + path, { method: body === undefined ? 'GET' : 'POST', headers, body: body === undefined ? undefined : JSON.stringify(body) });
  const text = await response.text();
  return { status: response.status, body: text ? camelKeys(JSON.parse(text)) : null };
}

export function pkcePair() {
  const verifier = randomBytes(32).toString('base64url');
  return { verifier, challenge: createHash('sha256').update(verifier).digest('base64url') };
}

export async function identityToken(username = PLAIN) {
  const { challenge } = pkcePair();
  const login = await api(v2(IdentityV2Routes.login), { username, password: PASSWORD, codeChallenge: challenge });
  if (login.body?.kind !== 'session') throw new Error('Could not sign in as ' + username + ': ' + JSON.stringify(login.body));
  return login.body.session.token;
}
