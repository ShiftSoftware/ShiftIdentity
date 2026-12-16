import test from 'node:test';
import assert from 'node:assert/strict';
import { create, tokenDtoStore } from '../../src/index.ts';
import { IDENTITY, jwt, memoryStorage } from './helpers.js';
import { rotatingIdentity } from './rotating-identity.js';

const DOMAIN = 'apps.test';
const MINUTE = 60_000;

// One browser: the parent domain's cookies are shared, and every app has its own localStorage.
function browser(t) {
  const cookies = new Map();
  globalThis.document = {
    visibilityState: 'visible',
    addEventListener() {},
    removeEventListener() {},
    get cookie() { return [...cookies].map(([name, value]) => name + '=' + value).join('; '); },
    set cookie(text) {
      const [pair, ...attributes] = text.split(';');
      const [name, value] = pair.split('=');
      if (attributes.includes('max-age=0')) cookies.delete(name);
      else cookies.set(name, value);
    }
  };
  const clients = [];
  t.after(() => {
    for (const auth of clients) auth.dispose();
    delete globalThis.document;
  });
  t.mock.timers.enable({ apis: ['Date'], now: 1_000_000 });
  const identity = rotatingIdentity(Date.now);

  const loginJsApp = () => {
    const storage = memoryStorage();
    const auth = create({ identityUrl: IDENTITY, fetch: identity.fetch, refresh: { beforeExpiry: false },
      sessionStore: tokenDtoStore({ storage, cookieDomain: DOMAIN }), storage });
    clients.push(auth);
    return { auth, storage };
  };
  // What IdentityCookieStore and the 50 second timer of ShiftIdentity.Blazor do.
  const blazorApp = () => {
    const storage = memoryStorage();
    const save = (dto) => {
      document.cookie = 'refresh-token=' + dto.RefreshToken + ';max-age=2592000;domain=' + DOMAIN + ';path=/';
      storage.setItem('token', JSON.stringify(dto));
    };
    return {
      storage,
      signIn: () => save(identity.signIn()),
      refresh() {
        const answer = identity.renew(cookies.get('refresh-token'));
        if (answer.status === 200) save(answer.body.Session);
        return answer.status;
      },
      signOut() {
        document.cookie = 'refresh-token=;max-age=0;domain=' + DOMAIN + ';path=/';
        storage.removeItem('token');
      }
    };
  };
  return { cookies, identity, loginJsApp, blazorApp, pass: (ms) => t.mock.timers.tick(ms) };
}

test('a sign-in in a Blazor app signs in the Login JS app next to it', async (t) => {
  const { loginJsApp, blazorApp } = browser(t);
  blazorApp().signIn();
  const { auth } = loginJsApp();
  assert.equal(auth.getUser(), null);
  assert.equal((await auth.getToken()).kind, 'tokenAvailable');
  assert.equal(auth.getUser().username, 'jane');
});

test('both apps renew one session for hours without ending it', async (t) => {
  const { identity, loginJsApp, blazorApp, pass } = browser(t);
  const blazor = blazorApp();
  blazor.signIn();
  const { auth } = loginJsApp();
  for (let i = 0; i < 60; i++) {
    assert.equal((await auth.getToken()).kind, 'tokenAvailable');
    pass(4 * MINUTE);
    assert.equal(blazor.refresh(), 200);
    pass(MINUTE);
  }
  assert.equal(identity.ended, false);
});

test('the Blazor app can renew from what Login JS saved', async (t) => {
  const { cookies, loginJsApp, blazorApp } = browser(t);
  const { auth, storage } = loginJsApp();
  await auth.signIn({ username: 'jane', password: 'pw' });
  assert.equal(cookies.get('refresh-token'), JSON.parse(storage.getItem('token')).RefreshToken);
  assert.equal(blazorApp().refresh(), 200);
});

test('a session that the Blazor app renewed during our refresh is kept', async (t) => {
  const { identity, loginJsApp, blazorApp, pass, cookies } = browser(t);
  const blazor = blazorApp();
  blazor.signIn();
  const { auth } = loginJsApp();
  await auth.getToken();
  pass(16 * MINUTE);
  const asked = auth.getToken();
  blazor.refresh();
  assert.equal((await asked).kind, 'tokenAvailable');
  assert.equal(identity.ended, false);
  pass(20 * MINUTE);
  assert.equal((await auth.getToken()).kind, 'tokenAvailable');
  assert.ok(cookies.has('refresh-token'));
});

test('another user\'s sign-in next door never hands out the first user\'s token', async (t) => {
  const { loginJsApp } = browser(t);
  const { auth, storage } = loginJsApp();
  const dto = (sub) => ({ Token: jwt({ sub }), RefreshToken: jwt({ sub }), Flow: 0, UserData: { Username: sub } });
  storage.setItem('token', JSON.stringify(dto('kim')));
  document.cookie = 'refresh-token=' + dto('kim').RefreshToken + ';path=/';
  assert.equal((await auth.getToken()).token, dto('kim').Token);
  document.cookie = 'refresh-token=' + dto('sam').RefreshToken + ';path=/';
  assert.equal((await auth.getToken()).kind, 'signInRequired');
});

test('a sign-out in the Blazor app signs the Login JS app out', async (t) => {
  const { loginJsApp, blazorApp } = browser(t);
  const blazor = blazorApp();
  blazor.signIn();
  const { auth } = loginJsApp();
  await auth.getToken();
  blazor.signOut();
  assert.deepEqual(await auth.getToken(), { kind: 'signInRequired', reason: 'noSession' });
  assert.equal(auth.getUser(), null);
});

test('a sign-out in the Login JS app removes the shared cookie and ends the session', async (t) => {
  const { cookies, identity, loginJsApp, blazorApp } = browser(t);
  blazorApp().signIn();
  const { auth } = loginJsApp();
  await auth.getToken();
  await auth.signOut();
  assert.equal(cookies.has('refresh-token'), false);
  assert.equal(identity.ended, true);
});
