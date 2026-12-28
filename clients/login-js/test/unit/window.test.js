import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { create } from '../../src/index.ts';
import { IDENTITY, client, fakeIdentity, memoryStorage, refused, session, tokenDto } from './helpers.js';

const EXCHANGE = '/api/identity/v2/app-code/token';
const LOGIN = '/api/identity/v2/login';
const LOGOUT = '/api/identity/v2/logout';

const until = async (ready) => {
  for (let i = 0; i < 200 && !ready(); i++) await new Promise((resolve) => setTimeout(resolve, 5));
  assert.ok(ready());
};
const opener = () => {
  const windows = [];
  return { windows, openWindow: () => { windows.push({ location: { href: '' } }); return windows.at(-1); } };
};
const address = (window) => new URL(window.location.href);
// What Identity does after the sign-in: it returns to the app's own address in the window.
const cameBack = (window, code = 'abc') => {
  const auth = create({ identityUrl: IDENTITY, appId: 'demo-app', storage: memoryStorage(), fetch: fakeIdentity({}).fetch });
  return auth.handleRedirect('http://app.test/Auth/Token?AuthCode=' + code + '&ReturnUrl=' + encodeURIComponent(address(window).searchParams.get('ReturnUrl')));
};

test('the window opens Identity\'s page, and this page exchanges the code for its own session', async () => {
  const { windows, openWindow } = opener();
  const { auth, identity, storage } = client({ [EXCHANGE]: [session()] }, { openWindow });
  const signingIn = auth.signInWithWindow();
  assert.equal(windows.length, 1, 'opens before anything else, or the browser blocks it');
  await until(() => windows[0].location.href);
  const url = address(windows[0]);
  assert.equal(url.origin + url.pathname, IDENTITY + '/Identity/Auth/AuthCode');
  assert.equal(url.searchParams.get('AppId'), 'demo-app');
  assert.equal(url.searchParams.has('SignOut'), false);
  assert.deepEqual([...storage.items.keys()], [], 'the verifier stays in memory');

  assert.deepEqual(await cameBack(windows[0]), { kind: 'window', received: true });
  assert.equal((await signingIn).kind, 'signedIn');
  const { code, codeVerifier } = identity.calls.at(-1).body;
  assert.equal(code, 'abc');
  assert.equal(createHash('sha512').update(codeVerifier).digest('hex').toUpperCase(), url.searchParams.get('CodeChallenge'));
  assert.equal(auth.getUser().username, 'jane');
});

test('two tabs that sign in at the same time do not disturb each other', async () => {
  const pages = [opener(), opener()].map((page) => ({ ...page, ...client({ [EXCHANGE]: [session()] }, { openWindow: page.openWindow }) }));
  const signingIn = pages.map(({ auth }) => auth.signInWithWindow());
  await until(() => pages.every(({ windows }) => windows[0].location.href));
  await cameBack(pages[0].windows[0], 'first');
  assert.equal((await signingIn[0]).kind, 'signedIn');
  assert.equal(pages[1].auth.getUser(), null);
  await cameBack(pages[1].windows[0], 'second');
  assert.equal((await signingIn[1]).kind, 'signedIn');
  assert.deepEqual(pages.map(({ identity }) => identity.calls.map((call) => call.body.code)), [['first'], ['second']]);
});

test('a blocked window, a refused code and no answer are told apart', async () => {
  assert.deepEqual(await client({}, { openWindow: () => null }).auth.signInWithWindow(), { kind: 'blocked' });
  for (const [answer, kind] of [[refused(0), 'refused'], ['network', 'temporarilyUnavailable']]) {
    const { windows, openWindow } = opener();
    const { auth } = client({ [EXCHANGE]: [answer] }, { openWindow });
    const signingIn = auth.signInWithWindow();
    await until(() => windows[0].location.href);
    await cameBack(windows[0]);
    assert.equal((await signingIn).kind, kind);
  }
});

test('a second press takes the place of the first', async () => {
  const { windows, openWindow } = opener();
  const { auth, identity } = client({ [EXCHANGE]: [session()] }, { openWindow });
  const first = auth.signInWithWindow();
  await until(() => windows[0].location.href);
  const second = auth.signInWithWindow();
  assert.deepEqual(await first, { kind: 'cancelled' });
  await until(() => windows[1].location.href);
  await cameBack(windows[1]);
  assert.equal((await second).kind, 'signedIn');
  assert.equal(identity.calls.length, 1);
  const third = auth.signInWithWindow();
  auth.dispose();
  assert.deepEqual(await third, { kind: 'cancelled' });
});

test('a sign-out ends the attempt, and a window from before it cannot bring the user back', async () => {
  const { windows, openWindow } = opener();
  const { auth, identity, storage } = client({ [LOGOUT]: [{ status: 200, body: null }] }, { openWindow });
  const first = auth.signInWithWindow();
  await until(() => windows[0].location.href);
  await auth.signOut();
  assert.deepEqual(await first, { kind: 'cancelled' });

  storage.removeItem('loginjs.session.signedOut');
  const second = auth.signInWithWindow();
  await until(() => windows[1].location.href);
  storage.setItem('loginjs.session.signedOut', 'true'); // What a sign-out in another tab leaves.
  await cameBack(windows[1]);
  assert.deepEqual(await second, { kind: 'refused', reason: 'noPendingSignIn' });
  assert.equal(identity.calls.length, 0);
});

test('a sign-out while the code is on its way does not bring the user back', async () => {
  for (const before of [false, true]) {
    const { windows, openWindow } = opener();
    const { auth, identity } = client({ [EXCHANGE]: [session()], [LOGOUT]: [{ status: 200, body: null }] }, {
      openWindow,
      fetch: async (url, init) => {
        if (String(url).endsWith(EXCHANGE)) await auth.signOut();
        return identity.fetch(url, init);
      }
    });
    if (before) await auth.signOut();
    const signingIn = auth.signInWithWindow();
    await until(() => windows[0].location.href);
    await cameBack(windows[0]);
    assert.deepEqual(await signingIn, { kind: 'refused', reason: 'noPendingSignIn' });
    assert.equal(auth.getUser(), null);
  }
});

test('after a sign-out, the window asks Identity\'s page to end its session', async () => {
  const { windows, openWindow } = opener();
  const { auth } = client({ [LOGIN]: [session()], [LOGOUT]: [{ status: 200, body: null }] }, { openWindow });
  await auth.signIn({ username: 'jane', password: 'pw' });
  await auth.signOut();
  void auth.signInWithWindow();
  await until(() => windows[0].location.href);
  assert.equal(address(windows[0]).searchParams.get('SignOut'), 'true');
  auth.dispose();
});

test('an app on Identity\'s own address opens the sign-in page and takes the session that it saved', async () => {
  const { windows, openWindow } = opener();
  const { auth, storage, identity } = client({}, { openWindow });
  const signingIn = auth.signInWithWindow({ loginUrl: IDENTITY + '/Identity/login' });
  await until(() => windows[0].location.href);
  assert.equal(address(windows[0]).pathname, '/Identity/login');
  storage.setItem('token', JSON.stringify(tokenDto()));
  assert.deepEqual(await cameBack(windows[0]), { kind: 'window', received: true });
  assert.equal((await signingIn).user.username, 'jane');
  assert.equal(identity.calls.length, 0);
});

test('a window that no page waits for says so, and sends nothing to Identity', async (t) => {
  t.mock.timers.enable({ apis: ['setTimeout'] });
  const { auth, identity } = client({});
  const returning = auth.handleRedirect('http://app.test/Auth/Token?AuthCode=abc&ReturnUrl=login-js-window%2Funknown');
  t.mock.timers.tick(3000);
  assert.deepEqual(await returning, { kind: 'window', received: false });
  assert.equal(identity.calls.length, 0);
});
