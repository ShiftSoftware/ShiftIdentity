import test from 'node:test';
import assert from 'node:assert/strict';
import { PASSWORD, USERNAME, liveClient } from './helpers.js';

test('a token near expiry is renewed through v2/refresh', async () => {
  const { auth, storage, skip } = liveClient();
  await auth.signIn({ username: USERNAME, password: PASSWORD });
  const first = await auth.getToken();
  const before = JSON.parse(storage.getItem('loginjs.session'));

  skip(15 * 60 * 1000);
  const renewed = await auth.getToken();
  assert.equal(renewed.kind, 'tokenAvailable');
  assert.notEqual(renewed.token, first.token);
  assert.notEqual(JSON.parse(storage.getItem('loginjs.session')).refreshToken, before.refreshToken);
  assert.equal(auth.getUser().username, USERNAME);
});

test('many callers share one refresh', async () => {
  const { auth, skip } = liveClient();
  await auth.signIn({ username: USERNAME, password: PASSWORD });
  skip(15 * 60 * 1000);
  const tokens = await Promise.all([auth.getToken(), auth.getToken(), auth.getToken()]);
  assert.equal(new Set(tokens.map((t) => t.token)).size, 1);
});

test('a refresh token Identity does not know signs the user out', async () => {
  const { storage } = liveClient();
  storage.setItem('loginjs.session', JSON.stringify({
    accessToken: 'a.e30.s', accessExpiresAt: Date.now() - 1000, refreshToken: 'not-a-real-refresh-token', refreshExpiresAt: null, userData: { Username: 'ghost' }, source: 'v2'
  }));
  const fresh = liveClient({ storage }).auth;
  assert.equal(fresh.getUser().username, 'ghost');
  assert.deepEqual(await fresh.getToken(), { kind: 'signInRequired', reason: 'invalidGrant' });
  assert.equal(fresh.getUser(), null);
});

test('an unreachable Identity keeps the session', async () => {
  const { auth, storage } = liveClient();
  await auth.signIn({ username: USERNAME, password: PASSWORD });
  const offline = liveClient({ storage, fetch: async () => { throw new TypeError('Failed to fetch'); } });
  offline.skip(15 * 60 * 1000);
  assert.equal((await offline.auth.getToken()).kind, 'temporarilyUnavailable');
  assert.notEqual(offline.auth.getUser(), null);
});
