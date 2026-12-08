import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { IDENTITY, client, memoryStorage, tokenDto } from './helpers.js';

const EXCHANGE = '/api/Auth/TokenWithAppIdOnly';

test('signInWithPage opens the AuthCode page with a SHA-512 challenge', async () => {
  let opened;
  const { auth, storage } = client({}, { navigate: (url) => { opened = new URL(url); } });
  await auth.signInWithPage({ returnUrl: '/orders?page=2' });

  assert.equal(opened.origin + opened.pathname, IDENTITY + '/Identity/Auth/AuthCode');
  assert.equal(opened.searchParams.get('AppId'), 'demo-app');
  assert.equal(opened.searchParams.get('ReturnUrl'), 'orders?page=2');
  const verifier = storage.getItem('loginjs.session.redirect');
  const expected = createHash('sha512').update(verifier).digest('hex').toUpperCase();
  assert.equal(opened.searchParams.get('CodeChallenge'), expected);
});

test('signInWithPage refuses a return address on another site', async () => {
  const { auth } = client({}, { navigate: () => {} });
  for (const returnUrl of ['https://evil.test/', '//evil.test', 'orders', '/\\evil']) {
    await assert.rejects(auth.signInWithPage({ returnUrl }), TypeError);
  }
});

test('handleRedirect exchanges the code once and returns the return address', async () => {
  const storage = memoryStorage();
  const { auth, identity } = client({ [EXCHANGE]: [{ status: 200, body: { Entity: tokenDto(), Message: null } }] }, { storage, navigate: () => {} });
  await auth.signInWithPage({ returnUrl: '/orders' });
  const verifier = storage.getItem('loginjs.session.redirect');

  const result = await auth.handleRedirect('http://app.test/Auth/Token?AuthCode=abc&ReturnUrl=orders');
  assert.equal(result.kind, 'signedIn');
  assert.equal(result.returnUrl, '/orders');
  assert.deepEqual(identity.calls[0].body, { AuthCode: 'abc', AppId: 'demo-app', CodeVerifier: verifier });
  assert.equal(JSON.parse(storage.getItem('loginjs.session')).source, 'app');
  assert.equal(storage.getItem('loginjs.session.redirect'), null);
});

test('handleRedirect without a code or a started sign-in is refused', async () => {
  const { auth } = client({});
  assert.deepEqual(await auth.handleRedirect('http://app.test/Auth/Token'), { kind: 'refused', reason: 'noCode' });
  assert.deepEqual(await auth.handleRedirect('http://app.test/Auth/Token?AuthCode=abc'), { kind: 'refused', reason: 'noPendingSignIn' });
});

test('a used or expired code is refused, and a down server keeps the verifier', async () => {
  const storage = memoryStorage();
  const { auth } = client({ [EXCHANGE]: ['network', { status: 400, body: { Message: { Body: 'Failed to genearate token' } } }] }, { storage, navigate: () => {} });
  await auth.signInWithPage({});
  const url = 'http://app.test/Auth/Token?AuthCode=abc';

  assert.deepEqual(await auth.handleRedirect(url), { kind: 'temporarilyUnavailable', cause: 'network' });
  assert.deepEqual(await auth.handleRedirect(url), { kind: 'refused', reason: 'invalidCode', serverMessage: 'Failed to genearate token' });
  assert.equal(auth.getUser(), null);
});

test('the page flow needs appId', async () => {
  const { auth } = client({}, { appId: undefined, navigate: () => {} });
  await assert.rejects(auth.signInWithPage({}), TypeError);
});
