import test from 'node:test';
import assert from 'node:assert/strict';
import { challenge, client, jwt, refused, session, tokenDto } from './helpers.js';

const LOGIN = '/api/identity/v2/login';
const REFRESH = '/api/identity/v2/refresh';

async function signedIn(routes) {
  const setup = client({ [LOGIN]: [session(tokenDto({ refresh: 'refresh-1' }))], ...routes });
  await setup.auth.signIn({ username: 'jane', password: 'x' });
  return setup;
}

test('without a session getToken asks for sign-in', async () => {
  const { auth } = client({});
  assert.deepEqual(await auth.getToken(), { kind: 'signInRequired', reason: 'noSession' });
});

test('a fresh token is handed out without a request', async () => {
  const { auth, identity } = await signedIn({});
  assert.equal((await auth.getToken()).kind, 'tokenAvailable');
  assert.equal(identity.calls.length, 1);
});

test('within a minute of expiry it refreshes once for many callers', async () => {
  const access = jwt({ jti: 'renewed' });
  const renewed = tokenDto({ access, refresh: 'refresh-2' });
  const { auth, identity, time } = await signedIn({ [REFRESH]: [session(renewed)] });
  time.advance(841_000);

  const results = await Promise.all([auth.getToken(), auth.getToken(), auth.getToken()]);
  assert.deepEqual(results.map((r) => r.token), [access, access, access]);
  assert.equal(identity.calls.filter((c) => c.path === REFRESH).length, 1);
  assert.equal(identity.calls.at(-1).body.refreshToken, 'refresh-1');
});

test('a refused refresh clears the session and tells listeners', async () => {
  const { auth, time } = await signedIn({ [REFRESH]: [refused(2)] });
  const seen = [];
  auth.onUserChange((user) => seen.push(user));
  time.advance(900_000);

  assert.deepEqual(await auth.getToken(), { kind: 'signInRequired', reason: 'invalidGrant' });
  assert.equal(auth.getUser(), null);
  assert.deepEqual(seen, [null]);
});

test('an owed step keeps the session, like the Blazor client', async () => {
  const { auth, identity, time, storage } = await signedIn({ [REFRESH]: [challenge(1), challenge(1), session()] });
  const seen = [];
  auth.onUserChange((user) => seen.push(user));
  time.advance(870_000);
  assert.equal((await auth.getToken()).kind, 'tokenAvailable');

  time.advance(60_000);
  assert.deepEqual(await auth.getToken(), { kind: 'signInRequired', reason: 'challenge', step: 'passwordChange' });
  assert.notEqual(auth.getUser(), null);
  assert.notEqual(storage.getItem('loginjs.session'), null);
  assert.deepEqual(seen, []);

  assert.equal((await auth.getToken()).kind, 'tokenAvailable');
  assert.equal(identity.calls.filter((c) => c.path === REFRESH).length, 3);
});

test('an unreachable server keeps the session and backs off', async () => {
  const { auth, identity, time } = await signedIn({ [REFRESH]: ['network', 'network', session()] });
  time.advance(870_000);
  assert.equal((await auth.getToken()).kind, 'tokenAvailable');

  time.advance(40_000);
  assert.deepEqual(await auth.getToken(), { kind: 'temporarilyUnavailable', cause: 'network', retryAfter: 4 });
  assert.deepEqual(await auth.getToken(), { kind: 'temporarilyUnavailable', cause: 'network', retryAfter: 4 });
  assert.equal(identity.calls.filter((c) => c.path === REFRESH).length, 2);

  time.advance(4_000);
  assert.equal((await auth.getToken()).kind, 'tokenAvailable');
  assert.notEqual(auth.getUser(), null);
});

test('a transient refusal is not a sign-out', async () => {
  const { auth, time } = await signedIn({ [REFRESH]: [refused(8, 503)] });
  time.advance(900_000);
  assert.equal((await auth.getToken()).kind, 'temporarilyUnavailable');
  assert.notEqual(auth.getUser(), null);
});

test('signing out during a refresh drops its answer', async () => {
  let release;
  const { auth, time, storage } = await signedIn({ [REFRESH]: [() => new Promise((resolve) => { release = resolve; })] });
  time.advance(900_000);
  const pending = auth.getToken();
  await new Promise((resolve) => setImmediate(resolve));
  await auth.signOut();
  release(session());

  assert.deepEqual(await pending, { kind: 'signInRequired', reason: 'signedOut' });
  assert.equal(storage.items.size, 0);
});

test('a session stored by an earlier version from the page flow renews at v2/refresh', async () => {
  const renewedToken = jwt({ sub: '2' });
  const { auth, identity, time, storage } = client({ [REFRESH]: [session(tokenDto({ access: renewedToken })), refused('InvalidGrant')] });
  const appSession = { accessToken: 'a.e30.s', accessExpiresAt: time.now() + 10_000, refreshToken: 'r', refreshExpiresAt: null, userData: null, source: 'app' };
  storage.setItem('loginjs.session', JSON.stringify(appSession));

  assert.equal((await auth.getToken()).token, renewedToken);
  assert.deepEqual(identity.calls.map((call) => call.path), [REFRESH]);
  assert.equal(JSON.parse(storage.getItem('loginjs.session')).source, 'v2');
  time.advance(900_000);
  assert.deepEqual(await auth.getToken(), { kind: 'signInRequired', reason: 'invalidGrant' });
  assert.equal(storage.getItem('loginjs.session'), null);
});

test('an expired refresh token signs out without a request', async () => {
  const { auth, identity, time, storage } = await signedIn({});
  const seen = [];
  auth.onUserChange((user) => seen.push(user));
  time.advance(2_592_000_000);

  assert.deepEqual(await auth.getToken(), { kind: 'signInRequired', reason: 'refreshTokenExpired' });
  assert.equal(auth.getUser(), null);
  assert.deepEqual(seen, [null]);
  assert.equal(storage.getItem('loginjs.session'), null);
  assert.equal(identity.calls.length, 1);
});

test('a token that is not a v2 access token is not stored', async () => {
  for (const access of [jwt({ shift_purpose: 'refresh' }), jwt({ shift_schema: '1' }), 'not-a-jwt']) {
    const { auth, time } = await signedIn({ [REFRESH]: [session(tokenDto({ access }))] });
    time.advance(900_000);
    assert.equal((await auth.getToken()).kind, 'temporarilyUnavailable');
    assert.notEqual(auth.getUser(), null);
  }
  const { auth } = client({ [LOGIN]: [session(tokenDto({ lifetime: 3600 }))] });
  assert.deepEqual(await auth.signIn({ username: 'jane', password: 'x' }), { kind: 'refused', reason: 'invalidGrant' });
});

test('a refresh that finishes after another tab signed out does not sign back in', async () => {
  let release;
  const { auth, time, storage } = await signedIn({ [REFRESH]: [() => new Promise((resolve) => { release = resolve; })] });
  time.advance(900_000);
  const pending = auth.getToken();
  await new Promise((resolve) => setImmediate(resolve));
  storage.removeItem('loginjs.session');
  release(session());

  assert.deepEqual(await pending, { kind: 'signInRequired', reason: 'signedOut' });
  assert.equal(storage.getItem('loginjs.session'), null);
  assert.equal(auth.getUser(), null);
});

test('a refusal that arrives after another tab signed in again keeps the new session', async () => {
  let release;
  const { auth, time, storage } = await signedIn({ [REFRESH]: [() => new Promise((resolve) => { release = resolve; })] });
  time.advance(900_000);
  const pending = auth.getToken();
  await new Promise((resolve) => setImmediate(resolve));
  const other = { accessToken: jwt({ jti: 'other-tab' }), accessExpiresAt: time.now() + 900_000, refreshToken: 'other-tab', refreshExpiresAt: null, userData: { Username: 'kim' }, source: 'v2' };
  storage.setItem('loginjs.session', JSON.stringify(other));
  release(refused(2));

  assert.equal((await pending).token, other.accessToken);
  assert.equal(JSON.parse(storage.getItem('loginjs.session')).refreshToken, 'other-tab');
  assert.equal(auth.getUser().username, 'kim');
});
