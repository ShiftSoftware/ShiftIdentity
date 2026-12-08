import test from 'node:test';
import assert from 'node:assert/strict';
import { PASSWORD, SQL_DATABASE, USERNAME, liveClient, sql } from './helpers.js';

test('a wrong password and an unknown user are both invalidProof', async () => {
  const { auth } = liveClient();
  assert.deepEqual(await auth.signIn({ username: USERNAME, password: 'wrong-password' }), { kind: 'refused', reason: 'invalidProof' });
  assert.deepEqual(await auth.signIn({ username: 'no-such-user-' + Date.now(), password: 'x' }), { kind: 'refused', reason: 'invalidProof' });
  assert.equal(auth.getUser(), null);
});

test('the right password signs in and stores the session', async () => {
  const { auth, storage } = liveClient();
  const seen = [];
  auth.onUserChange((user) => seen.push(user?.username));

  const result = await auth.signIn({ username: USERNAME, password: PASSWORD });
  assert.equal(result.kind, 'signedIn');
  assert.equal(result.user.username, USERNAME);
  assert.ok(result.user.id);
  assert.ok(Array.isArray(result.user.accessTrees));
  assert.deepEqual(seen, [USERNAME]);

  const stored = JSON.parse(storage.getItem('loginjs.session'));
  assert.equal(stored.source, 'v2');
  assert.ok(stored.accessExpiresAt > Date.now());
});

test('signOut clears the session', async () => {
  const { auth, storage } = liveClient();
  await auth.signIn({ username: USERNAME, password: PASSWORD });
  await auth.signOut();
  assert.equal(auth.getUser(), null);
  assert.equal(storage.getItem('loginjs.session'), null);
  assert.deepEqual(await auth.getToken(), { kind: 'signInRequired', reason: 'noSession' });
});

test('a forced password change answers stepRequired', { skip: !SQL_DATABASE && 'set LOGINJS_SQL_DATABASE to the host database' }, async () => {
  const where = "WHERE Username = '" + USERNAME.replace(/'/g, "''") + "'";
  sql('UPDATE ShiftIdentity.Users SET RequireChangePassword = 1 ' + where);
  try {
    const { auth } = liveClient();
    const result = await auth.signIn({ username: USERNAME, password: PASSWORD });
    assert.equal(result.kind, 'stepRequired');
    assert.equal(result.step, 'passwordChange');
    assert.equal(result.purpose, 'passwordChange');
    assert.equal(auth.getUser(), null);
  } finally {
    sql('UPDATE ShiftIdentity.Users SET RequireChangePassword = 0 ' + where);
  }
});
