import test from 'node:test';
import assert from 'node:assert/strict';
import { IdentityV2Routes } from '../../src/generated/identity.ts';
import { v2 } from '../../src/http.ts';
import { APP_CALLBACK, APP_ID, PLAIN, api, identityToken, liveClient } from './helpers.js';

async function codeFor(auth, storage, returnUrl) {
  let page;
  await liveClient({ storage, navigate: (url) => { page = new URL(url); } }).auth.signInWithPage({ returnUrl });
  const token = await identityToken();
  const created = await api(v2(IdentityV2Routes.appCode), {
    appId: page.searchParams.get('AppId'), codeChallenge: page.searchParams.get('CodeChallenge'), returnUrl: page.searchParams.get('ReturnUrl')
  }, token);
  assert.equal(created.body?.kind, 'appCode', JSON.stringify(created.body));
  return created.body;
}

test('the code from Identity is exchanged for an app session, once', async () => {
  const { auth, storage } = liveClient();
  const entity = await codeFor(auth, storage, '/orders');
  assert.equal(entity.appId, APP_ID);
  const callback = APP_CALLBACK + '?AuthCode=' + entity.code + '&ReturnUrl=' + entity.returnUrl;
  const verifier = storage.getItem('loginjs.session.redirect');

  const result = await auth.handleRedirect(callback);
  assert.equal(result.kind, 'signedIn');
  assert.equal(result.returnUrl, '/orders');
  assert.equal(result.user.username, PLAIN);
  assert.equal(JSON.parse(storage.getItem('loginjs.session')).source, 'v2');

  storage.setItem('loginjs.session.redirect', verifier);
  assert.deepEqual(await auth.handleRedirect(callback), { kind: 'refused', reason: 'invalidCode' });
});

test('an app session renews through v2/refresh', async () => {
  const { auth, storage, skip } = liveClient();
  const entity = await codeFor(auth, storage, '/');
  await auth.handleRedirect(APP_CALLBACK + '?AuthCode=' + entity.code);
  const first = await auth.getToken();

  skip(15 * 60 * 1000);
  const renewed = await auth.getToken();
  assert.equal(renewed.kind, 'tokenAvailable');
  assert.notEqual(renewed.token, first.token);
  assert.equal(auth.getUser().username, PLAIN);
});

test('a code exchanged with another device\'s verifier is refused', async () => {
  const { auth, storage } = liveClient();
  const entity = await codeFor(auth, storage, '/');
  storage.setItem('loginjs.session.redirect', crypto.randomUUID());
  assert.deepEqual(await auth.handleRedirect(APP_CALLBACK + '?AuthCode=' + entity.code), { kind: 'refused', reason: 'invalidCode' });
});
