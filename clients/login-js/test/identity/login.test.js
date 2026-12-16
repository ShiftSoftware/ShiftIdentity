import test from 'node:test';
import assert from 'node:assert/strict';
import { CHANGE, IDENTITY_URL, PASSWORD, PLAIN, liveClient } from './helpers.js';

test('a wrong password and an unknown user are both invalidProof', async () => {
  const { auth } = liveClient();
  assert.deepEqual(await auth.signIn({ username: PLAIN, password: 'wrong-password' }), { kind: 'refused', reason: 'invalidProof' });
  assert.deepEqual(await auth.signIn({ username: 'no-such-user-' + Date.now(), password: 'x' }), { kind: 'refused', reason: 'invalidProof' });
  assert.equal(auth.getUser(), null);
});

test('the right password signs in and stores the session', async () => {
  const { auth, storage } = liveClient();
  const seen = [];
  auth.onUserChange((user) => seen.push(user?.username));

  const result = await auth.signIn({ username: PLAIN, password: PASSWORD });
  assert.equal(result.kind, 'signedIn');
  assert.equal(result.user.username, PLAIN);
  assert.ok(result.user.id);
  assert.ok(Array.isArray(result.user.accessTrees));
  assert.deepEqual(seen, [PLAIN]);

  const stored = JSON.parse(storage.getItem('loginjs.session'));
  assert.ok(stored.accessToken);
  assert.ok(stored.accessExpiresAt > Date.now());
});

test('signOut works on a server without the logout address', async () => {
  const statuses = [];
  const { auth } = liveClient({ fetch: async (url, init) => {
    const response = await fetch(url, { ...init, headers: { ...init.headers, Origin: IDENTITY_URL } });
    statuses.push([new URL(url).pathname, response.status]);
    return response;
  } });
  await auth.signIn({ username: PLAIN, password: PASSWORD });
  await auth.signOut();
  assert.deepEqual(statuses.at(-1), ['/api/identity/v2/logout', 404]);
  assert.equal(auth.getUser(), null);
});

test('signOut clears the session', async () => {
  const { auth, storage } = liveClient();
  await auth.signIn({ username: PLAIN, password: PASSWORD });
  await auth.signOut();
  assert.equal(auth.getUser(), null);
  assert.equal(storage.getItem('loginjs.session'), null);
  assert.deepEqual(await auth.getToken(), { kind: 'signInRequired', reason: 'noSession' });
});

test('a forced password change answers stepRequired', async () => {
  const { auth } = liveClient();
  const result = await auth.signIn({ username: CHANGE, password: PASSWORD });
  assert.equal(result.kind, 'stepRequired');
  assert.equal(result.step, 'passwordChange');
  assert.equal(result.purpose, 'passwordChange');
  assert.equal(auth.getUser(), null);
});
