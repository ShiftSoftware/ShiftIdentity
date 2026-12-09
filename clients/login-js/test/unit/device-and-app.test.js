import test from 'node:test';
import assert from 'node:assert/strict';
import { challenge, client, memoryStorage, refused, tokenDto } from './helpers.js';

const DEVICE = '/api/identity/v2/device/';
const APP_CODE = '/api/identity/v2/app-code';

function signedIn() {
  const storage = memoryStorage();
  storage.setItem('loginjs.session', JSON.stringify({ accessToken: tokenDto().Token, accessExpiresAt: 9e15, refreshToken: 'r', refreshExpiresAt: null, userData: null, source: 'v2' }));
  return storage;
}
const view = (State, extra = {}) => ({ status: 200, body: { kind: 'deviceAuthorization', UserCode: 'BCDF-GHJK', ClientDisplayName: 'Lobby TV', AccountName: null, State, ExpiresAt: '2999-01-01T00:00:00Z', ...extra } });

test('a device code is read, approved and denied', async () => {
  const { auth, identity } = client({
    [DEVICE + 'BCDFGHJK']: [view(1)],
    [DEVICE + 'approve']: [view(2, { AccountName: 'jane' })],
    [DEVICE + 'deny']: [view(3)]
  });
  assert.deepEqual(await auth.readDevice('bcdf-ghjk'), { kind: 'device', userCode: 'BCDF-GHJK', clientName: 'Lobby TV', accountName: null, state: 'pending', expiresAt: '2999-01-01T00:00:00Z' });
  assert.equal(identity.calls[0].method, 'GET');
  assert.equal((await auth.approveDevice('BCDF GHJK', { username: 'jane', password: 'pw' })).state, 'approved');
  assert.deepEqual(identity.calls[1].body, { userCode: 'BCDFGHJK', username: 'jane', password: 'pw' });
  assert.equal((await auth.denyDevice('BCDFGHJK')).state, 'denied');
});

test('an account that owes a step cannot approve a device here', async () => {
  const { auth } = client({ [DEVICE + 'approve']: [{ status: 200, body: { kind: 'challenge', Challenge: { Step: 1, Handle: null, Purpose: 4 } } }] });
  assert.deepEqual(await auth.approveDevice('BCDFGHJK', { username: 'jane', password: 'pw' }),
    { kind: 'stepRequired', step: 'passwordChange', purpose: 'passwordChange', canContinue: false });
});

test('createAppCode sends the bearer token and builds the callback', async () => {
  const issued = { kind: 'appCode', Code: '0f8fad5b-d9cb-469f-a165-70867728950e', ExpiresAt: '2999-01-01T00:00:00Z', AppId: 'tickets', AppDisplayName: 'Tickets', RedirectUri: 'https://tickets.test/', ReturnUrl: 'orders?id=1' };
  const { auth, identity } = client({ [APP_CODE]: [{ status: 200, body: issued }] }, { storage: signedIn() });
  const result = await auth.createAppCode({ appId: 'tickets', codeChallenge: 'C', returnUrl: 'orders?id=1' });
  assert.equal(result.kind, 'appCode');
  assert.equal(result.appName, 'Tickets');
  assert.equal(result.callbackUrl, 'https://tickets.test/Auth/Token?AuthCode=0f8fad5b-d9cb-469f-a165-70867728950e&ReturnUrl=orders%3Fid%3D1');
  assert.equal(identity.calls[0].headers.Authorization, 'Bearer ' + tokenDto().Token);
  assert.deepEqual(identity.calls[0].body, { appId: 'tickets', codeChallenge: 'C', returnUrl: 'orders?id=1' });
});

test('createAppCode without a session asks for sign-in; a session that can no longer make a code ends', async () => {
  const empty = client({});
  assert.deepEqual(await empty.auth.createAppCode({ appId: 'a', codeChallenge: 'c' }), { kind: 'signInRequired', reason: 'noSession' });

  for (const [answer, expected] of [
    [refused('InvalidGrant'), { kind: 'signInRequired', reason: 'sessionEnded' }],
    [refused('AccountUnavailable'), { kind: 'signInRequired', reason: 'sessionEnded' }],
    [challenge(1), { kind: 'signInRequired', reason: 'challenge', step: 'passwordChange' }]
  ]) {
    const storage = signedIn();
    const { auth } = client({ [APP_CODE]: [answer] }, { storage });
    assert.deepEqual(await auth.createAppCode({ appId: 'a', codeChallenge: 'c' }), expected);
    assert.equal(storage.getItem('loginjs.session'), null);
  }
});

test('createAppCode refused for another reason keeps the session', async () => {
  for (const [answer, expected] of [
    [refused('StaleOperation', 409), { kind: 'refused', reason: 'appCodeRefused' }],
    [{ status: 200, body: { Entity: { Code: 'x', RedirectUri: 'https://tickets.test/' } } }, { kind: 'refused', reason: 'appCodeRefused' }],
    [{ status: 503, body: null }, { kind: 'temporarilyUnavailable', cause: 'server', status: 503 }]
  ]) {
    const storage = signedIn();
    const { auth } = client({ [APP_CODE]: [answer] }, { storage });
    assert.deepEqual(await auth.createAppCode({ appId: 'a', codeChallenge: 'c' }), expected);
    assert.notEqual(storage.getItem('loginjs.session'), null);
  }
});
