import test from 'node:test';
import assert from 'node:assert/strict';
import { APP_ID, USERNAME, api, identityToken, liveClient } from './helpers.js';

async function codeFor(auth, storage, returnUrl) {
  let page;
  await liveClient({ storage, navigate: (url) => { page = new URL(url); } }).auth.signInWithPage({ returnUrl });
  const { token } = await identityToken();
  const created = await api('/api/Auth/AuthCode', {
    AppId: page.searchParams.get('AppId'), CodeChallenge: page.searchParams.get('CodeChallenge'), ReturnUrl: page.searchParams.get('ReturnUrl')
  }, token);
  assert.equal(created.status, 200, JSON.stringify(created.body));
  return created.body.Entity;
}

test('the code from Identity is exchanged for an app session, once', async () => {
  const { auth, storage } = liveClient();
  const entity = await codeFor(auth, storage, '/orders');
  assert.equal(entity.AppId, APP_ID);
  const callback = 'http://localhost:5300/Auth/Token?AuthCode=' + entity.Code + '&ReturnUrl=' + entity.ReturnUrl;
  const verifier = storage.getItem('loginjs.session.redirect');

  const result = await auth.handleRedirect(callback);
  assert.equal(result.kind, 'signedIn');
  assert.equal(result.returnUrl, '/orders');
  assert.equal(result.user.username, USERNAME);
  assert.equal(JSON.parse(storage.getItem('loginjs.session')).source, 'app');

  storage.setItem('loginjs.session.redirect', verifier);
  assert.deepEqual(await auth.handleRedirect(callback), { kind: 'refused', reason: 'invalidCode', serverMessage: 'Failed to generate the token' });
});

test('an app session renews through api/Auth/Refresh', async () => {
  const { auth, storage, skip } = liveClient();
  const entity = await codeFor(auth, storage, '/');
  await auth.handleRedirect('http://localhost:5300/Auth/Token?AuthCode=' + entity.Code);
  const first = await auth.getToken();

  skip(15 * 60 * 1000);
  const renewed = await auth.getToken();
  assert.equal(renewed.kind, 'tokenAvailable');
  assert.notEqual(renewed.token, first.token);
  assert.equal(auth.getUser().username, USERNAME);
});

test('a code exchanged with another device\'s verifier is refused', async () => {
  const { auth, storage } = liveClient();
  const entity = await codeFor(auth, storage, '/');
  storage.setItem('loginjs.session.redirect', crypto.randomUUID());
  assert.deepEqual(await auth.handleRedirect('http://localhost:5300/Auth/Token?AuthCode=' + entity.Code), { kind: 'refused', reason: 'invalidCode', serverMessage: 'Failed to generate the token' });
});
