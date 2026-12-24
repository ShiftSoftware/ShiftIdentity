import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { getRandomValues, randomUUID, subtle } from 'node:crypto';

// Node's own Request needs TextDecoder when it is first used.
new Request('https://api.test');
for (const name of ['window', 'document', 'location', 'localStorage', 'sessionStorage', 'navigator', 'crypto', 'btoa', 'atob', 'TextEncoder', 'TextDecoder']) {
  delete globalThis[name];
  assert.equal(globalThis[name], undefined, name);
}
const { create } = await import('../../src/index.ts');
const { IDENTITY, challenge, fakeIdentity, jwt, refused, session, tokenDto } = await import('./helpers.js');

const V2 = '/api/identity/v2/';
// The same three functions as expo-crypto.
const crypto = { getRandomValues, randomUUID, digest: (algorithm, data) => subtle.digest(algorithm, data) };

function asyncStorage() {
  const items = new Map();
  const later = () => new Promise((resolve) => setImmediate(resolve));
  return {
    items,
    async getItem(key) { await later(); return items.get(key) ?? null; },
    async setItem(key, value) { assert.match(key, /^[\w.-]+$/); await later(); items.set(key, value); },
    async removeItem(key) { await later(); items.delete(key); }
  };
}

function app(routes, options = {}) {
  const identity = fakeIdentity(routes);
  const storage = options.storage ?? asyncStorage();
  const opened = [];
  const auth = create({ identityUrl: IDENTITY, appId: 'demo-app', storage, crypto, fetch: identity.fetch, navigate: async (url) => { opened.push(new URL(url)); }, ...options });
  return { auth, identity, storage, opened };
}

const credentials = { username: 'jane', password: 'pw' };
const step = (number, purpose, more = {}) => ({ status: 200, body: { kind: 'challenge', Challenge: { Step: number, Handle: 'h', Purpose: purpose, ...more } } });
const answer = (kind, more = {}) => ({ status: 200, body: { kind, ...more } });

test('a sign-in is saved before it answers, and a restarted app reads it back', async () => {
  const { auth, storage } = app({ [V2 + 'login']: [session()] });
  assert.equal((await auth.signIn(credentials)).kind, 'signedIn');
  assert.ok(storage.items.has('loginjs.session'));

  const seen = [];
  const restarted = app({}, { storage }).auth;
  restarted.onUserChange((user) => seen.push(user.username));
  assert.equal(restarted.getUser(), null);
  await restarted.ready;
  assert.equal(restarted.getUser().username, 'jane');
  assert.deepEqual(seen, ['jane']);
});

test('a call made before the stored session is read waits for it', async () => {
  const { auth, storage } = app({ [V2 + 'login']: [session()] });
  await auth.signIn(credentials);
  assert.equal((await app({}, { storage }).auth.getToken()).kind, 'tokenAvailable');
});

test('storage that cannot be read is signed out; one that cannot be written keeps the running session', async (t) => {
  const errors = t.mock.method(console, 'error', () => {});
  const broken = async () => { throw new Error('keychain'); };
  const { auth } = app({ [V2 + 'login']: [session()] }, { storage: { getItem: broken, setItem: broken, removeItem: broken } });
  await auth.ready;
  assert.equal(auth.getUser(), null);
  assert.equal((await auth.signIn(credentials)).kind, 'signedIn');
  assert.equal((await auth.getToken()).kind, 'tokenAvailable');
  assert.equal(errors.mock.callCount(), 1);
});

test('MFA', async () => {
  const { auth } = app({ [V2 + 'login']: [step(0, 1)], [V2 + 'login/mfa']: [refused(1), session()] });
  assert.deepEqual(await auth.signIn(credentials), { kind: 'mfaRequired' });
  assert.equal((await auth.completeMfa('000000')).kind, 'refused');
  assert.equal((await auth.completeMfa('123456')).kind, 'signedIn');
});

test('a forced password change, with the password asked again', async () => {
  const { auth } = app({
    [V2 + 'login']: [step(5, 4)],
    [V2 + 'password-change/password']: [step(1, 4)],
    [V2 + 'password-change/complete']: [answer('passwordChanged', { Continuation: session().body })]
  });
  assert.equal((await auth.signIn(credentials)).step, 'password');
  assert.equal((await auth.confirmPassword('pw')).step, 'passwordChange');
  assert.equal((await auth.changePassword('a-new-password')).passwordChanged, true);
});

test('setting up an authenticator app, and replacing a lost one', async () => {
  const setup = { NewAuthenticator: { Secret: 'ABC', Uri: 'otpauth://totp/x', Svg: '<svg/>' } };
  const { auth } = app({
    [V2 + 'login']: [step(3, 2, setup)],
    [V2 + 'mfa/recover']: [step(3, 2, setup)],
    [V2 + 'mfa/confirm']: [answer('mfaChanged', { Continuation: session().body })]
  });
  assert.equal((await auth.signIn(credentials)).authenticator.uri, 'otpauth://totp/x');
  assert.equal((await auth.confirmAuthenticator('123456')).authenticatorChanged, true);
  assert.equal((await auth.recoverAuthenticator({ ...credentials, recoveryCode: 'code' })).step, 'mfaEnrollment');
  assert.equal((await auth.confirmAuthenticator('123456')).kind, 'signedIn');
});

test('cancelling a step', async () => {
  const { auth, identity } = app({ [V2 + 'login']: [step(0, 1)], [V2 + 'operations/cancel']: [answer('cancelled')] });
  await auth.signIn(credentials);
  await auth.cancelStep();
  assert.equal(identity.calls.at(-1).path, V2 + 'operations/cancel');
  assert.equal((await auth.completeMfa('123456')).reason, 'noPendingSignIn');
});

test('forgot password and email verification, from the link in the email', async () => {
  const opened = (purpose) => answer('securityLinkOpened', { PageHandle: 'page', MaskedTarget: 'j***@x.test', Purpose: purpose, ExpiresAt: '2999-01-01T00:00:00Z' });
  const { auth } = app({
    [V2 + 'password-reset/request']: [answer('deliveryRequested')],
    [V2 + 'email-verification/request']: [answer('deliveryRequested')],
    [V2 + 'security-link/open']: [(request) => opened(request.body.purpose)],
    [V2 + 'password-reset/complete']: [answer('returnToLogin')],
    [V2 + 'email-verification/complete']: [answer('emailVerificationCompleted', { RedirectUrl: null })]
  });
  assert.deepEqual(await auth.requestPasswordReset('jane'), { kind: 'emailRequested' });
  assert.deepEqual(await auth.requestEmailVerification('jane'), { kind: 'emailRequested' });
  const reset = await auth.openSecurityLink({ grant: 'g', purpose: 'passwordResetEmail' });
  assert.deepEqual(await auth.completePasswordReset(reset.handle, 'a-new-password'), { kind: 'passwordReset' });
  const verify = await auth.openSecurityLink({ grant: 'g', purpose: 'emailVerify' });
  assert.equal((await auth.completeEmailVerification(verify.handle)).kind, 'emailVerified');
});

test('Microsoft: the state is saved before the browser opens, and the return is completed', async () => {
  const { auth, opened, storage } = app({
    [V2 + 'providers']: [{ status: 200, body: { Microsoft: true, Google: false } }],
    [V2 + 'providers/microsoft/start']: [answer('providerRedirect', { Url: 'https://login.microsoftonline.com/x' })],
    [V2 + 'providers/microsoft/complete']: [session()]
  }, { navigate: async () => { opened.push(storage.items.has('loginjs.session.provider')); } });
  assert.equal((await auth.getProviders()).microsoft, true);
  assert.deepEqual(await auth.signInWithProvider('microsoft', { returnUrl: '/home' }), { kind: 'redirecting' });
  assert.deepEqual(opened, [true]);
  const result = await auth.handleProviderReturn('demo://signin#microsoft=handle');
  assert.equal(result.kind, 'signedIn');
  assert.equal(result.returnUrl, '/home');
});

test('sign-in through Identity\'s page comes back on a deep link', async () => {
  const { auth, opened, identity } = app({ [V2 + 'app-code/token']: [session()] });
  await auth.signInWithPage({ returnUrl: '/orders' });
  assert.match(opened[0].searchParams.get('CodeChallenge'), /^[0-9A-F]{128}$/);
  const result = await auth.handleRedirect('demo://auth/Auth/Token?AuthCode=code&ReturnUrl=orders');
  assert.equal(result.kind, 'signedIn');
  assert.equal(result.returnUrl, '/orders');
  const { codeVerifier } = identity.calls.at(-1).body;
  const digest = Buffer.from(await subtle.digest('SHA-512', Buffer.from(codeVerifier))).toString('hex').toUpperCase();
  assert.equal(opened[0].searchParams.get('CodeChallenge'), digest);
});

test('without a URL or navigate, the page flow says what to pass', async () => {
  const { auth } = app({}, { navigate: undefined });
  await assert.rejects(auth.handleRedirect(), /pass the URL/);
  await assert.rejects(auth.handleProviderReturn(), /pass the URL/);
  await assert.rejects(auth.signInWithPage(), /pass navigate/);
});

test('device sign-in and an app code', async () => {
  const device = (state) => answer('deviceAuthorization', { UserCode: 'ABCD', ClientDisplayName: 'TV', AccountName: null, State: state, ExpiresAt: '2999-01-01T00:00:00Z' });
  const { auth } = app({
    [V2 + 'login']: [session()],
    [V2 + 'device/ABCD']: [device(0)],
    [V2 + 'device/approve']: [device(1)],
    [V2 + 'device/deny']: [device(2)],
    [V2 + 'app-code']: [answer('appCode', { Code: 'code', AppId: 'other', AppDisplayName: 'Other', RedirectUri: 'https://other.test' })]
  });
  for (const result of [await auth.readDevice('ab-cd'), await auth.approveDevice('abcd', credentials), await auth.denyDevice('abcd')]) {
    assert.equal(result.kind, 'device', JSON.stringify(result));
  }
  await auth.signIn(credentials);
  assert.equal((await auth.createAppCode({ appId: 'other', codeChallenge: 'c' })).kind, 'appCode');
});

test('a token is renewed and saved, put on a request, and dropped on sign-out', async () => {
  const renewed = tokenDto({ access: jwt({ jti: 'renewed' }), refresh: 'refresh-2' });
  let sent;
  const { auth, storage, identity } = app({ [V2 + 'login']: [session()], [V2 + 'refresh']: [session(renewed)], [V2 + 'logout']: [answer('devicesSignedOut', { Count: 1 })] }, {
    fetch: (input, init) => {
      if (typeof input === 'string') return identity.fetch(input, init);
      sent = input;
      return Promise.resolve({ status: 200 });
    }
  });
  await auth.signIn(credentials);
  assert.equal((await auth.getToken({ renew: true })).token, renewed.Token);
  assert.equal(JSON.parse(storage.items.get('loginjs.session')).refreshToken, 'refresh-2');
  await auth.fetch('https://api.test/orders');
  assert.equal(sent.headers.get('Authorization'), 'Bearer ' + renewed.Token);
  await auth.signOut();
  assert.deepEqual([...storage.items.keys()], ['loginjs.session.signedOut']);
  assert.equal(auth.getUser(), null);
});

test('an app in the background does not renew', async (t) => {
  t.mock.timers.enable({ apis: ['setTimeout', 'Date'], now: 1_000_000 });
  let changed;
  const visibility = { active: false, isVisible: () => visibility.active, onChange(listener) { changed = listener; return () => { changed = null; }; } };
  const { auth, identity } = app({ [V2 + 'login']: [session()], [V2 + 'refresh']: [session()] }, { visibility });
  await auth.signIn(credentials);
  t.mock.timers.tick(14.5 * 60_000);
  await new Promise((resolve) => setImmediate(resolve));
  assert.equal(identity.calls.length, 1);
  visibility.active = true;
  changed();
  await new Promise((resolve) => setImmediate(resolve));
  assert.equal(identity.calls.length, 2);
  auth.dispose();
  assert.equal(changed, null);
});

test('the core loads no auth pages code', () => {
  const seen = new Set();
  const walk = (url) => {
    if (seen.has(url.href)) return;
    seen.add(url.href);
    for (const [, path] of readFileSync(url, 'utf8').matchAll(/(?:from|import\()\s*'(\.[^']+)'/g)) walk(new URL(path, url));
  };
  walk(new URL('../../src/index.ts', import.meta.url));
  assert.ok(seen.size > 10);
  assert.deepEqual([...seen].filter((file) => file.includes('auth-pages')), []);
});

test('with asynchronous storage a sign-out reaches Identity\'s page once', async () => {
  const opened = [];
  const { auth } = app({ [V2 + 'app-code/token']: [session()] }, { navigate: async (url) => { opened.push(new URL(url).searchParams.get('SignOut')); } });
  await auth.signOut();
  await auth.signInWithPage();
  assert.equal((await auth.handleRedirect('http://app.test/Auth/Token?AuthCode=abc')).kind, 'signedIn');
  await auth.signInWithPage();
  assert.deepEqual(opened, ['true', null]);
});
