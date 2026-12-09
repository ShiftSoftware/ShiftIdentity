import test from 'node:test';
import assert from 'node:assert/strict';
import { client, memoryStorage, session } from './helpers.js';

const V2 = '/api/identity/v2/';

test('getProviders reads the enabled providers, and none when the route fails', async () => {
  const { auth } = client({ [V2 + 'providers']: [{ status: 200, body: { Microsoft: true, Google: false, MicrosoftDomains: ['corp.test'] } }, 'network'] });
  assert.deepEqual(await auth.getProviders(), { microsoft: true, google: false, microsoftDomains: ['corp.test'] });
  assert.deepEqual(await auth.getProviders(), { microsoft: false, google: false, microsoftDomains: [] });
});

test('a provider sign-in goes to the provider and completes with the same verifier', async () => {
  let opened;
  const storage = memoryStorage();
  const { auth, identity } = client({
    [V2 + 'providers/microsoft/start']: [{ status: 200, body: { kind: 'providerRedirect', Url: 'https://login.microsoftonline.com/x' } }],
    [V2 + 'providers/microsoft/complete']: [session()]
  }, { storage, navigate: (url) => { opened = url; } });
  assert.deepEqual(await auth.signInWithProvider('microsoft', { returnUrl: '/orders', callbackUrl: 'https://app.test/sign-in' }), { kind: 'redirecting' });
  assert.equal(opened, 'https://login.microsoftonline.com/x');
  assert.equal(identity.calls[0].body.appId, 'demo-app');
  assert.equal(identity.calls[0].body.callbackUrl, 'https://app.test/sign-in');

  const result = await auth.handleProviderReturn('https://app.test/sign-in#microsoft=handle-9');
  assert.equal(result.kind, 'signedIn');
  assert.equal(result.returnUrl, '/orders');
  assert.equal(identity.calls[1].body.handle, 'handle-9');
  assert.equal(storage.getItem('loginjs.session.provider'), null);
});

test('a provider address on another site is refused', async () => {
  let opened = null;
  const { auth } = client({ [V2 + 'providers/google/start']: [{ status: 200, body: { kind: 'providerRedirect', Url: 'https://evil.test/' } }] }, { navigate: (url) => { opened = url; } });
  assert.equal((await auth.signInWithProvider('google', { callbackUrl: 'https://app.test/' })).reason, 'invalidGrant');
  assert.equal(opened, null);
});

test('a provider error in the return is a refusal; no fragment is not a return', async () => {
  const { auth } = client({});
  assert.equal(await auth.handleProviderReturn('https://identity.test/Identity/login'), null);
  const result = await auth.handleProviderReturn('https://identity.test/Identity/login#google-error=ProviderAccountNotFound');
  assert.equal(result.reason, 'providerAccountNotFound');
  assert.equal(result.provider, 'google');
});

test('without an appId the sign-in names no app, so it returns to the Identity login page', async () => {
  const { auth, identity } = client({ [V2 + 'providers/google/start']: [{ status: 200, body: { kind: 'providerRedirect', Url: 'https://accounts.google.com/x' } }] }, { appId: undefined, navigate: () => {} });
  assert.deepEqual(await auth.signInWithProvider('google'), { kind: 'redirecting' });
  assert.equal(identity.calls[0].body.appId, undefined);
  assert.equal(identity.calls[0].body.callbackUrl, undefined);
});

test('an app outside a browser page must name its callbackUrl', async () => {
  const { auth } = client({});
  await assert.rejects(auth.signInWithProvider('google'), TypeError);
});
