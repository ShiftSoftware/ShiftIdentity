import test from 'node:test';
import assert from 'node:assert/strict';
import { create } from '../../src/index.ts';
import { IDENTITY, OLD_REFRESH, client, jwt, memoryStorage, refused, session, tokenDto } from './helpers.js';

const REFRESH = '/api/identity/v2/refresh';
const entity = (dto) => ({ status: 200, body: { Entity: dto, Message: null } });

// What a Blazor app on ShiftIdentity.Blazor leaves in this browser.
function blazorUser(dto = tokenDto()) {
  const storage = memoryStorage();
  storage.setItem('token', JSON.stringify(dto));
  return storage;
}
const expired = (more) => jwt({ sub: '1', exp: 900, ...more });

test('a user signed in by the Blazor app stays signed in when Login JS takes over', async () => {
  const { auth, identity } = client({}, { storage: blazorUser() });
  assert.equal(auth.getUser().username, 'jane');
  assert.equal((await auth.getToken()).token, tokenDto().Token);
  assert.equal(identity.calls.length, 0);
});

test('a Blazor session whose access token ran out is renewed, and Blazor can read the new one', async () => {
  const storage = blazorUser(tokenDto({ access: expired() }));
  const { auth, identity } = client({ [REFRESH]: [session(tokenDto({ refresh: 'refresh-2' }))] }, { storage });
  assert.equal((await auth.getToken()).kind, 'tokenAvailable');
  assert.equal(identity.calls[0].body.refreshToken, 'refresh-1');
  assert.equal(JSON.parse(storage.getItem('token')).RefreshToken, 'refresh-2');
});

test('an Identity server that renews app sessions only at its older address keeps the user signed in', async () => {
  for (const answer of [refused('InvalidGrant'), { status: 404, body: null }]) {
    const { auth, identity } = client({ [REFRESH]: [answer], [OLD_REFRESH]: [entity(tokenDto({ refresh: 'refresh-2' }))] },
      { storage: blazorUser(tokenDto({ access: expired() })) });
    assert.equal((await auth.getToken()).kind, 'tokenAvailable');
    assert.deepEqual(identity.calls.map((call) => [call.path, call.body.refreshToken]), [[REFRESH, 'refresh-1'], [OLD_REFRESH, 'refresh-1']]);
    assert.equal(auth.getUser().username, 'jane');
  }
});

test('a session from before v2 becomes a v2 session', async () => {
  const { auth } = client({ [REFRESH]: [refused('InvalidGrant')], [OLD_REFRESH]: [entity(tokenDto())] },
    { storage: blazorUser(tokenDto({ access: jwt({ shift_schema: undefined }) })) });
  assert.equal(auth.getUser(), null);
  assert.equal((await auth.getToken()).kind, 'tokenAvailable');
  assert.equal(auth.getUser().username, 'jane');
});

test('the session ends only when both addresses refuse it', async () => {
  const ended = client({ [REFRESH]: [refused('InvalidGrant')] }, { storage: blazorUser(tokenDto({ access: expired() })) });
  assert.deepEqual(await ended.auth.getToken(), { kind: 'signInRequired', reason: 'invalidGrant' });
  assert.equal(ended.storage.getItem('token'), null);

  for (const answer of ['network', { status: 503, body: null }]) {
    const kept = client({ [REFRESH]: [refused('InvalidGrant')], [OLD_REFRESH]: [answer] }, { storage: blazorUser(tokenDto({ access: expired() })) });
    assert.equal((await kept.auth.getToken()).kind, 'temporarilyUnavailable');
    assert.notEqual(kept.storage.getItem('token'), null);
  }
});

test('a refusal that names the account is not asked again at the older address', async () => {
  const { auth, identity } = client({ [REFRESH]: [refused('AccountUnavailable')] }, { storage: blazorUser(tokenDto({ access: expired() })) });
  assert.deepEqual(await auth.getToken(), { kind: 'signInRequired', reason: 'accountUnavailable' });
  assert.equal(identity.calls.length, 1);
});

test('a session that Login JS 0.3.0 stored goes on, in the shared place', async () => {
  const storage = blazorUser(tokenDto({ refresh: 'left-behind', username: 'old' }));
  storage.setItem('loginjs.session', JSON.stringify({ accessToken: tokenDto().Token, accessExpiresAt: 1_900_000, refreshToken: 'mine', refreshExpiresAt: null, userData: { Username: 'jane' } }));
  const { auth } = client({}, { storage });
  assert.equal(auth.getUser().username, 'jane');
  assert.equal(JSON.parse(storage.getItem('token')).RefreshToken, 'mine');
  assert.equal(storage.getItem('loginjs.session'), null);
});

test('storageKey keeps the session apart from the Blazor apps', async () => {
  const storage = blazorUser();
  const { auth } = client({ '/api/identity/v2/login': [session()] }, { storage, storageKey: 'mine' });
  assert.equal(auth.getUser(), null);
  await auth.signIn({ username: 'jane', password: 'pw' });
  assert.notEqual(storage.getItem('mine'), null);
  assert.throws(() => create({ identityUrl: IDENTITY, storage, storageKey: 'mine', cookieDomain: 'apps.test' }), TypeError);
});

test('a Blazor object hears about user changes, and one that is gone does no harm', async () => {
  const { auth } = client({ '/api/identity/v2/login': [session()] });
  const heard = [];
  const stop = auth.onUserChange({ invokeMethodAsync: async (method, user) => { heard.push([method, user?.username]); throw new Error('disposed'); } }, 'UserChanged');
  await auth.signIn({ username: 'jane', password: 'pw' });
  stop();
  await auth.signOut();
  assert.deepEqual(heard, [['UserChanged', 'jane']]);
});

test('the same user signing in again after Blazor signed them out is told to listeners', async () => {
  const storage = blazorUser();
  const { auth } = client({ '/api/identity/v2/login': [session()] }, { storage });
  const heard = [];
  auth.onUserChange((user) => heard.push(user?.username));
  storage.removeItem('token');
  await auth.signIn({ username: 'jane', password: 'pw' });
  assert.deepEqual(heard, [undefined, 'jane']);
});
