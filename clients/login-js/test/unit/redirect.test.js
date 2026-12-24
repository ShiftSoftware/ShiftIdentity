import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { IDENTITY, challenge, client, memoryStorage, refused, session, tokenDto } from './helpers.js';

const EXCHANGE = '/api/identity/v2/app-code/token';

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

test('after a sign-out, signInWithPage asks the page to end its session, until a sign-in through it is done', async () => {
  const opened = [];
  const storage = memoryStorage();
  const { auth } = client({ [EXCHANGE]: [session()] }, { storage, navigate: (url) => { opened.push(new URL(url)); } });
  await auth.signInWithPage();
  await auth.signOut();
  await auth.signInWithPage();
  await auth.signInWithPage(); // The first page did not load.
  assert.equal((await auth.handleRedirect('http://app.test/Auth/Token?AuthCode=abc')).kind, 'signedIn');
  await auth.signInWithPage();
  assert.deepEqual(opened.map((url) => url.searchParams.get('SignOut')), [null, 'true', 'true', null]);
});

test('a sign-in with the app\'s own form does not make the page forget the sign-out', async () => {
  const opened = [];
  const LOGIN = '/api/identity/v2/login';
  const { auth, storage } = client({ [LOGIN]: [session()] }, { navigate: (url) => { opened.push(new URL(url)); } });
  await auth.signOut();
  await auth.signIn({ username: 'jane', password: 'pw' });
  await auth.signInWithPage(); // With the form's session.
  storage.removeItem('token'); // It ran out.
  await auth.signInWithPage();
  assert.deepEqual(opened.map((url) => url.searchParams.get('SignOut')), ['true', 'true']);
});

test('a page opened before the sign-out cannot bring the user back', async () => {
  const { auth } = client({ [EXCHANGE]: [session()] }, { navigate: () => {} });
  await auth.signInWithPage();
  await auth.signOut();
  assert.deepEqual(await auth.handleRedirect('http://app.test/Auth/Token?AuthCode=abc'), { kind: 'refused', reason: 'noPendingSignIn' });
});

test('apps that share the refresh cookie share the sign-out, and a session in one of them comes first', async (t) => {
  const cookies = new Map();
  globalThis.document = {
    get cookie() { return [...cookies].map(([name, value]) => name + '=' + value).join('; '); },
    set cookie(text) {
      const [pair, ...rest] = text.split(';');
      const [name, value] = pair.split('=');
      assert.ok(rest.includes('domain=example.test'));
      if (rest.includes('max-age=0')) cookies.delete(name); else cookies.set(name, value);
    }
  };
  t.after(() => { delete globalThis.document; });
  const opened = [];
  const app = (appId) => client({ [EXCHANGE]: [session()] }, { appId, cookieDomain: 'example.test', visibility: { isVisible: () => true, onChange: () => () => {} }, refresh: { beforeExpiry: false }, navigate: (url) => { opened.push(new URL(url).searchParams.get('SignOut')); } }).auth;
  const [hub, services] = [app('hub'), app('services')];

  await hub.signOut();
  await services.signInWithPage();
  assert.equal((await services.handleRedirect('http://app.test/Auth/Token?AuthCode=abc')).kind, 'signedIn');
  assert.deepEqual([...cookies.keys()], ['refresh-token']);
  await hub.signOut();
  cookies.set('refresh-token', 'of-an-app-from-before-this');
  await services.signInWithPage();
  cookies.delete('refresh-token');
  await services.signInWithPage();
  assert.deepEqual(opened, ['true', null, 'true']);

  // Services has the page open when the user signs out of the hub.
  assert.equal((await services.handleRedirect('http://app.test/Auth/Token?AuthCode=abc')).kind, 'signedIn');
  cookies.clear();
  await services.signInWithPage();
  await hub.signOut();
  assert.deepEqual(await services.handleRedirect('http://app.test/Auth/Token?AuthCode=abc'), { kind: 'refused', reason: 'noPendingSignIn' });
  await services.signInWithPage();
  assert.equal(opened.at(-1), 'true');
});

test('a client without an app leaves no marker', async () => {
  const { auth, storage } = client({}, { appId: undefined });
  await auth.signOut();
  assert.equal(storage.items.size, 0);
});

test('an app that opens the page as soon as the user is gone still asks for it', async () => {
  let opened;
  const { auth } = client({ [EXCHANGE]: [session()] }, { navigate: (url) => { opened ??= new URL(url); } });
  await auth.signInWithPage();
  await auth.handleRedirect('http://app.test/Auth/Token?AuthCode=abc');
  opened = undefined;
  let page;
  auth.onUserChange((user) => { if (!user) page = auth.signInWithPage(); });
  await auth.signOut();
  await page;
  assert.equal(opened.searchParams.get('SignOut'), 'true');
});

test('a sign-out that cannot be written down still signs out', async () => {
  const storage = memoryStorage();
  const { auth } = client({ [EXCHANGE]: [session()] }, { storage, navigate: () => {} });
  await auth.signInWithPage();
  await auth.handleRedirect('http://app.test/Auth/Token?AuthCode=abc');
  storage.setItem = () => { throw new Error('full'); };
  await auth.signOut();
  assert.equal(auth.getUser(), null);
  assert.equal(storage.getItem('token'), null);
});

test('handleRedirect exchanges the code once and returns the return address', async () => {
  const storage = memoryStorage();
  const { auth, identity } = client({ [EXCHANGE]: [session()] }, { storage, navigate: () => {} });
  await auth.signInWithPage({ returnUrl: '/orders' });
  const verifier = storage.getItem('loginjs.session.redirect');

  const result = await auth.handleRedirect('http://app.test/Auth/Token?AuthCode=abc&ReturnUrl=orders');
  assert.equal(result.kind, 'signedIn');
  assert.equal(result.returnUrl, '/orders');
  assert.deepEqual(identity.calls[0].body, { appId: 'demo-app', code: 'abc', codeVerifier: verifier });
  assert.ok(JSON.parse(storage.getItem('token')).Token);
  assert.equal(storage.getItem('loginjs.session.redirect'), null);
});

test('handleRedirect without a code or a started sign-in is refused', async () => {
  const { auth } = client({});
  assert.deepEqual(await auth.handleRedirect('http://app.test/Auth/Token'), { kind: 'refused', reason: 'noCode' });
  assert.deepEqual(await auth.handleRedirect('http://app.test/Auth/Token?AuthCode=abc'), { kind: 'refused', reason: 'noPendingSignIn' });
});

test('a used or expired code is refused, and a down server keeps the verifier', async () => {
  const storage = memoryStorage();
  const { auth } = client({ [EXCHANGE]: ['network', refused('InvalidGrant')] }, { storage, navigate: () => {} });
  await auth.signInWithPage({});
  const url = 'http://app.test/Auth/Token?AuthCode=abc';

  assert.deepEqual(await auth.handleRedirect(url), { kind: 'temporarilyUnavailable', cause: 'network' });
  assert.deepEqual(await auth.handleRedirect(url), { kind: 'refused', reason: 'invalidCode' });
  assert.equal(auth.getUser(), null);
  assert.equal(storage.getItem('loginjs.session.redirect'), null);
});

test('an Identity without the exchange address says in the console that it must be upgraded', async (t) => {
  const written = t.mock.method(console, 'error', () => {});
  const { auth } = client({ [EXCHANGE]: [{ status: 404, body: null }, { status: 405, body: null }, refused('InvalidGrant')] }, { navigate: () => {} });
  for (let i = 0; i < 3; i++) {
    await auth.signInWithPage({});
    assert.deepEqual(await auth.handleRedirect('http://app.test/Auth/Token?AuthCode=abc'), { kind: 'refused', reason: 'invalidCode' });
  }

  const messages = written.mock.calls.map((call) => call.arguments[0]);
  assert.equal(messages.length, 2);
  for (const [i, status] of ['404', '405'].entries()) {
    assert.ok(messages[i].includes(status) && messages[i].includes(IDENTITY + EXCHANGE) && messages[i].includes('Upgrade the Identity host'), messages[i]);
  }
});

test('a step that the account now owes, or an answer of the old shape, gives no session', async () => {
  const storage = memoryStorage();
  const { auth } = client({ [EXCHANGE]: [challenge(1), { status: 200, body: { Entity: tokenDto(), Message: null } }] }, { storage, navigate: () => {} });
  for (let i = 0; i < 2; i++) {
    await auth.signInWithPage({});
    assert.deepEqual(await auth.handleRedirect('http://app.test/Auth/Token?AuthCode=abc'), { kind: 'refused', reason: 'invalidCode' });
    assert.equal(storage.getItem('token'), null);
  }
});

test('the page flow needs appId', async () => {
  const { auth } = client({}, { appId: undefined, navigate: () => {} });
  await assert.rejects(auth.signInWithPage({}), TypeError);
});
