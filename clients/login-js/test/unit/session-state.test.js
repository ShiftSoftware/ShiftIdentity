import test from 'node:test';
import assert from 'node:assert/strict';
import { create, tokenDtoStore } from '../../src/index.ts';
import { IDENTITY, challenge, client, fakeIdentity, jwt, memoryStorage, refused, session, tokenDto } from './helpers.js';

const LOGIN = '/api/identity/v2/login';
const LOGOUT = '/api/identity/v2/logout';
const REFRESH = '/api/identity/v2/refresh';
const CREDENTIALS = { username: 'jane', password: 'pw' };
const INVALID_GRANT = 2;
const ACCOUNT_UNAVAILABLE = 6;

function watch(auth) {
  const seen = [];
  auth.onSessionChange((change) => seen.push(change.state === 'ended' ? 'ended ' + change.reason : change.state));
  return seen;
}

async function signedIn(routes, options) {
  const page = client({ [LOGIN]: [session()], ...routes }, options);
  const seen = watch(page.auth);
  await page.auth.signIn(CREDENTIALS);
  return { ...page, seen };
}

test('a refused renewal ends the session, and the state comes before the user', async () => {
  const { auth, seen } = await signedIn({ [REFRESH]: [refused(INVALID_GRANT)] });
  const order = [];
  auth.onUserChange((user) => order.push('user ' + user));
  auth.onSessionChange((change) => order.push(change));
  assert.equal((await auth.getToken({ renew: true })).kind, 'signInRequired');
  assert.deepEqual(seen, ['signedIn', 'ended invalidGrant']);
  assert.deepEqual(order, [{ state: 'ended', userId: 'u1', reason: 'invalidGrant' }, 'user null']);
  await auth.getToken();
  assert.equal(seen.length, 2);
});

test('a sign-out, a disabled account and an unreachable Identity do not end the session', async () => {
  const out = await signedIn({ [LOGOUT]: [{ status: 200, body: null }] });
  await out.auth.signOut();
  assert.deepEqual(out.seen, ['signedIn', 'signedOut']);

  const disabled = await signedIn({ [REFRESH]: [refused(ACCOUNT_UNAVAILABLE)] });
  assert.equal((await disabled.auth.getToken({ renew: true })).reason, 'accountUnavailable');
  assert.deepEqual(disabled.seen, ['signedIn', 'signedOut']);

  const away = await signedIn({ [REFRESH]: ['network'] });
  away.time.advance(901_000);
  assert.equal((await away.auth.getToken()).kind, 'temporarilyUnavailable');
  assert.deepEqual(away.seen, ['signedIn']);
});

test('a step that the account must do first ends the session, once its access token has run out', async () => {
  const { auth, seen, time, storage } = await signedIn({ [REFRESH]: [challenge(1), challenge(1), session(tokenDto({ refresh: 'refresh-2' }))] });
  assert.equal((await auth.getToken({ renew: true })).kind, 'tokenAvailable');
  assert.deepEqual(seen, ['signedIn']);
  time.advance(901_000);
  assert.equal((await auth.getToken()).reason, 'challenge');
  assert.deepEqual(seen, ['signedIn', 'ended challenge']);
  assert.ok(storage.getItem('token'));
  await auth.getToken();
  assert.deepEqual(seen, ['signedIn', 'ended challenge', 'signedIn']);
});

test('a page that starts with a session that is over is signed out', async () => {
  for (const claims of [{ sub: '1' }, { sub: '1', shift_schema: undefined }]) {
    const time = 5_000_000_000_000;
    for (const answer of [refused(INVALID_GRANT), challenge(1)]) {
      const storage = memoryStorage();
      storage.setItem('token', JSON.stringify(tokenDto({ access: jwt(claims) })));
      const { auth } = client({ [REFRESH]: [answer] }, { storage, now: () => time });
      const seen = watch(auth);
      assert.equal((await auth.getToken()).kind, 'signInRequired');
      assert.deepEqual(seen, ['signedOut']);
    }
  }
});

test('Blazor hears it through interop', async () => {
  const calls = [];
  const { auth } = client({ [LOGIN]: [session()] });
  auth.onSessionChange({ invokeMethodAsync: async (...args) => { calls.push(args); } }, 'SessionChanged');
  await auth.signIn(CREDENTIALS);
  assert.deepEqual(calls, [['SessionChanged', { state: 'signedIn', userId: 'u1' }]]);
  assert.throws(() => auth.onSessionChange(null), TypeError);
});

// Two tabs of one app share its storage, and the browser tells each about the other's writes.
function twoTabs(t, routes) {
  const listeners = [];
  globalThis.document = { visibilityState: 'visible', addEventListener() {}, removeEventListener() {}, cookie: '' };
  globalThis.window = globalThis;
  globalThis.addEventListener = (name, listener) => { listeners.push(listener); };
  globalThis.removeEventListener = () => {};
  const storage = memoryStorage();
  const identity = fakeIdentity(routes);
  const open = () => {
    const auth = create({ identityUrl: IDENTITY, appId: 'demo-app', storage, fetch: identity.fetch, refresh: { beforeExpiry: false } });
    return { auth, seen: watch(auth), tell: listeners.at(-1) };
  };
  const tabs = [open(), open()];
  t.after(() => {
    for (const { auth } of tabs) auth.dispose();
    for (const name of ['document', 'window', 'addEventListener', 'removeEventListener']) delete globalThis[name];
  });
  return { tabs, storage, tell: (tab) => tab.tell({ key: 'token' }) };
}

test('the other tab learns whether the session ended or the user signed out, and that the user is back', async (t) => {
  const { tabs: [first, second], tell } = twoTabs(t, { [LOGIN]: [session()], [REFRESH]: [refused(INVALID_GRANT)], [LOGOUT]: [{ status: 200, body: null }] });
  await first.auth.signIn(CREDENTIALS);
  tell(second);
  await first.auth.getToken({ renew: true });
  tell(second);
  assert.deepEqual(second.seen, ['signedIn', 'ended endedElsewhere']);
  await first.auth.signIn(CREDENTIALS);
  tell(second);
  await first.auth.signOut();
  tell(second);
  assert.deepEqual(second.seen, ['signedIn', 'ended endedElsewhere', 'signedIn', 'signedOut']);
});

test('a tab that was waiting goes to sign-in when the user signs out elsewhere', async (t) => {
  const { tabs: [first, second], tell } = twoTabs(t, { [LOGIN]: [session()], [REFRESH]: [refused(INVALID_GRANT)], [LOGOUT]: [{ status: 200, body: null }] });
  await first.auth.signIn(CREDENTIALS);
  tell(second);
  await first.auth.getToken({ renew: true });
  tell(second);
  await first.auth.signOut();
  tell(second);
  assert.deepEqual(second.seen, ['signedIn', 'ended endedElsewhere', 'signedOut']);
});

test('a token that an app removed by itself is a sign-out', async (t) => {
  const { tabs: [first, second], storage, tell } = twoTabs(t, { [LOGIN]: [session()] });
  await first.auth.signIn(CREDENTIALS);
  tell(second);
  storage.removeItem('token');
  tell(second);
  assert.deepEqual(second.seen, ['signedIn', 'signedOut']);
});

test('a page that saw the end itself also hears a sign-out in another tab', async (t) => {
  const { tabs: [first, second], tell } = twoTabs(t, { [LOGIN]: [session()], [REFRESH]: [refused(INVALID_GRANT)] });
  await first.auth.signIn(CREDENTIALS);
  tell(second);
  await first.auth.getToken({ renew: true });
  await second.auth.signOut();
  tell(first);
  assert.deepEqual(first.seen, ['signedIn', 'ended invalidGrant', 'signedOut']);
});

test('a session that the app saved by itself is noticed at the next getToken, and its end is not a sign-out', async () => {
  const { auth, storage, time } = client({ [REFRESH]: [refused(INVALID_GRANT)] });
  const seen = watch(auth);
  storage.setItem('token', JSON.stringify(tokenDto({ access: jwt({ sub: '1', exp: 2_000 }) })));
  await auth.getToken();
  time.advance(1_500_000);
  await auth.getToken();
  assert.deepEqual(seen, ['signedIn', 'ended invalidGrant']);
});

test('with asynchronous storage, the page knows by itself that the session ended', async () => {
  const items = memoryStorage();
  const storage = Object.fromEntries(['getItem', 'setItem', 'removeItem'].map((name) => [name, async (...args) => items[name](...args)]));
  const { auth } = client({ [LOGIN]: [session()], [REFRESH]: [refused(INVALID_GRANT)] }, { storage });
  await auth.ready;
  const seen = watch(auth);
  await auth.signIn(CREDENTIALS);
  await auth.getToken({ renew: true });
  assert.deepEqual(seen, ['signedIn', 'ended invalidGrant']);

  let saved = null;
  const own = client({ [LOGIN]: [session()], [REFRESH]: [refused(INVALID_GRANT)] },
    { storage, sessionStore: { read: () => saved, write: (value) => { saved = value; }, clear: () => { saved = null; } } });
  const seenThere = watch(own.auth);
  await own.auth.signIn(CREDENTIALS);
  await own.auth.getToken({ renew: true });
  assert.deepEqual(seenThere, ['signedIn', 'ended invalidGrant']);
});

// Apps on one parent domain share its cookies, and each has its own storage. The browser removes a cookie after its time.
function sharedDomain(t) {
  const cookies = new Map();
  let now = 1_000_000;
  globalThis.document = {
    visibilityState: 'visible', addEventListener() {}, removeEventListener() {},
    get cookie() { return [...cookies].filter(([, { until }]) => until > now).map(([name, { value }]) => name + '=' + value).join('; '); },
    set cookie(text) {
      const [pair, ...attributes] = text.split(';');
      const [name, value] = pair.split('=');
      cookies.set(name, { value, until: now + Number(attributes.find((item) => item.startsWith('max-age=')).slice(8)) * 1000 });
    }
  };
  const opened = [];
  t.after(() => {
    for (const auth of opened) auth.dispose();
    delete globalThis.document;
  });
  const open = (routes, options = { cookieDomain: 'apps.test', appId: 'demo-app' }) => {
    const auth = create({ identityUrl: IDENTITY, storage: memoryStorage(), fetch: fakeIdentity(routes).fetch, now: () => now, refresh: { beforeExpiry: false }, ...options });
    opened.push(auth);
    return { auth, seen: watch(auth) };
  };
  return { open, advance: (ms) => { now += ms; } };
}
const identitysPage = () => ({ sessionStore: tokenDtoStore({ cookieDomain: 'apps.test', storage: memoryStorage() }) });

test('apps that share the cookie learn that another app, or Identity\'s own page, was refused', async (t) => {
  for (const [name, options] of [['another app', undefined], ['its own page', identitysPage()]]) await t.test(name, async (t) => {
    const { open, advance } = sharedDomain(t);
    const app = open({ [LOGIN]: [session()] });
    await app.auth.signIn(CREDENTIALS);
    const other = open({ [REFRESH]: [refused(INVALID_GRANT)] }, options);
    advance(1000);
    assert.equal((await other.auth.getToken()).kind, 'signInRequired');
    await app.auth.getToken();
    assert.deepEqual(app.seen, ['signedIn', 'ended endedElsewhere']);
  });
});

test('Identity\'s own page, without a session, does not turn an ended session into a sign-out', async (t) => {
  const { open, advance } = sharedDomain(t);
  const app = open({ [LOGIN]: [session()], [REFRESH]: [refused(INVALID_GRANT)] });
  const other = open({ [REFRESH]: [session()] });
  await app.auth.signIn(CREDENTIALS);
  await other.auth.getToken();
  assert.deepEqual(other.seen, ['signedIn']);
  await app.auth.getToken({ renew: true });
  advance(1000);
  await open({}, identitysPage()).auth.signOut(); // What the page does when an app asks it to end its session.
  await app.auth.getToken();
  assert.deepEqual(app.seen, ['signedIn', 'ended invalidGrant']);
  await other.auth.getToken();
  await other.auth.signOut();
  await app.auth.getToken();
  assert.deepEqual(app.seen, ['signedIn', 'ended invalidGrant', 'signedOut']);
});

test('a refused app code ends the session, and a disabled account signs the user out', async () => {
  for (const [answer, state] of [[refused(INVALID_GRANT), 'ended sessionEnded'], [challenge(1), 'ended challenge'], [refused(ACCOUNT_UNAVAILABLE), 'signedOut']]) {
    const { auth, seen } = await signedIn({ '/api/identity/v2/app-code': [answer] });
    assert.equal((await auth.createAppCode({ appId: 'other', codeChallenge: 'x' })).kind, 'signInRequired');
    assert.deepEqual(seen, ['signedIn', state]);
  }
});

test('a shared session that ran out of time has ended, and one that was signed out has not', async (t) => {
  for (const [signsOut, expected] of [[false, 'ended refreshTokenExpired'], [true, 'signedOut']]) await t.test(expected, async (t) => {
    const { open, advance } = sharedDomain(t);
    const app = open({ [LOGIN]: [session({ ...tokenDto(), RefreshTokenLifeTimeInSeconds: 3600 })] });
    await app.auth.signIn(CREDENTIALS);
    if (signsOut) await open({ [LOGOUT]: [{ status: 200, body: null }] }).auth.signOut();
    advance(3_600_000);
    await app.auth.getToken();
    assert.deepEqual(app.seen, ['signedIn', expected]);
  });
});
