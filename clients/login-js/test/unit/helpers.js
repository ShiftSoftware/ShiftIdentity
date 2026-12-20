import { create } from '../../src/index.ts';

export const IDENTITY = 'https://identity.test';
export const OLD_REFRESH = '/api/Auth/Refresh';

export function memoryStorage() {
  const items = new Map();
  return {
    getItem: (key) => (items.has(key) ? items.get(key) : null),
    setItem: (key, value) => items.set(key, String(value)),
    removeItem: (key) => items.delete(key),
    items
  };
}

export function jwt(payload) {
  const encode = (value) => Buffer.from(JSON.stringify(value)).toString('base64url');
  const claims = { shift_schema: '2', shift_purpose: 'access', exp: 4_000_000_000, ...payload };
  return encode({ alg: 'none' }) + '.' + encode(claims) + '.sig';
}

export function tokenDto({ access = jwt({ sub: '1' }), refresh = 'refresh-1', lifetime = 900, username = 'jane' } = {}) {
  return {
    Token: access,
    TokenLifeTimeInSeconds: lifetime,
    RefreshToken: refresh,
    RefreshTokenLifeTimeInSeconds: 2592000,
    Flow: 0,
    UserData: { ID: 'u1', Username: username, FullName: 'Jane Doe', Emails: [{ Email: 'jane@example.com', IsVerified: false }], Phones: null }
  };
}

export function fakeIdentity(routes) {
  const calls = [];
  const fetch = async (url, init) => {
    const path = url.slice(IDENTITY.length);
    const request = { path, method: init.method, headers: init.headers, body: init.body === undefined ? undefined : JSON.parse(init.body) };
    calls.push(request);
    // The older renewal address refuses unless a test gives it an answer.
    const queue = routes[path] ?? (path === OLD_REFRESH ? [{ status: 400, body: { Entity: null } }] : undefined);
    if (!queue || queue.length === 0) throw new Error('No answer queued for ' + path);
    let answer = queue.length > 1 ? queue.shift() : queue[0];
    if (typeof answer === 'function') answer = await answer(request);
    if (answer === 'network') throw new TypeError('Failed to fetch');
    if (answer === 'hang') {
      return new Promise((_, reject) => init.signal.addEventListener('abort', () => reject(new DOMException('Aborted', 'AbortError'))));
    }
    return { status: answer.status, text: async () => JSON.stringify(answer.body) };
  };
  return { fetch, calls };
}

export function clock(start = 1_000_000) {
  const state = { now: start };
  return { now: () => state.now, advance: (ms) => { state.now += ms; } };
}

export function client(routes, options = {}) {
  const identity = fakeIdentity(routes);
  const time = clock();
  const storage = options.storage ?? memoryStorage();
  const auth = create({ identityUrl: IDENTITY, appId: 'demo-app', storage, fetch: identity.fetch, now: time.now, ...options });
  return { auth, identity, time, storage };
}

export const session = (body = tokenDto()) => ({ status: 200, body: { kind: 'session', Session: body } });
export const refused = (code, status = 400) => ({ status, body: { kind: 'refused', Code: code, PasswordFailure: null } });
export const challenge = (step, handle = null) => ({ status: 200, body: { kind: 'challenge', Challenge: { Step: step, Handle: handle, Purpose: 1 } } });
