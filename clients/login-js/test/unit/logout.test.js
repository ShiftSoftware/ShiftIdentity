import test from 'node:test';
import assert from 'node:assert/strict';
import { create } from '../../src/index.ts';
import { IDENTITY, client, memoryStorage, session } from './helpers.js';
import { rotatingIdentity } from './rotating-identity.js';

const LOGIN = '/api/identity/v2/login';
const LOGOUT = '/api/identity/v2/logout';

test('signOut ends the session on the server', async () => {
  const identity = rotatingIdentity(Date.now);
  const auth = create({ identityUrl: IDENTITY, storage: memoryStorage(), fetch: identity.fetch });
  await auth.signIn({ username: 'jane', password: 'pw' });
  await auth.signOut();
  assert.equal(identity.ended, true);
  assert.equal(auth.getUser(), null);
  auth.dispose();
});

test('signOut sends the refresh token, after the session here is gone', async () => {
  let userThen;
  const { auth, identity, storage } = client({ [LOGIN]: [session()], [LOGOUT]: [() => {
    userThen = auth.getUser();
    return { status: 200, body: { kind: 'devicesSignedOut', Count: 1 } };
  }] });
  await auth.signIn({ username: 'jane', password: 'pw' });
  await auth.signOut();
  assert.deepEqual(identity.calls.at(-1).body, { refreshToken: 'refresh-1' });
  assert.equal(userThen, null);
  assert.deepEqual([...storage.items.keys()], ['loginjs.session.signedOut']);
});

test('a server without the route, an error or no answer does not stop the sign-out', async () => {
  for (const answer of [{ status: 404, body: null }, { status: 500, body: null }, 'network']) {
    const { auth, storage } = client({ [LOGIN]: [session()], [LOGOUT]: [answer] });
    await auth.signIn({ username: 'jane', password: 'pw' });
    await auth.signOut();
    assert.equal(auth.getUser(), null);
    assert.deepEqual([...storage.items.keys()], ['loginjs.session.signedOut']);
  }
});

test('signOut waits three seconds at most for the server', async (t) => {
  t.mock.timers.enable({ apis: ['setTimeout'] });
  const { auth } = client({ [LOGIN]: [session()], [LOGOUT]: ['hang'] });
  await auth.signIn({ username: 'jane', password: 'pw' });
  const leaving = auth.signOut();
  assert.equal(auth.getUser(), null);
  t.mock.timers.tick(3000);
  await leaving;
});

test('signOut without a session sends nothing', async () => {
  const { auth, identity } = client({});
  await auth.signOut();
  assert.equal(identity.calls.length, 0);
});
