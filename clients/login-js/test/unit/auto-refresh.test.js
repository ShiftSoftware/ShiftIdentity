import test from 'node:test';
import assert from 'node:assert/strict';
import { create, tokenDtoStore } from '../../src/index.ts';
import { IDENTITY, jwt, memoryStorage } from './helpers.js';
import { rotatingIdentity } from './rotating-identity.js';

// Node 22 has no Web Locks.
if (!navigator.locks) {
  let last = Promise.resolve();
  const request = (name, options, action) => {
    const result = last.then(action);
    last = result.catch(() => {});
    return result;
  };
  Object.defineProperty(navigator, 'locks', { value: { request } });
}

const MINUTE = 60_000;
const settle = async () => { for (let i = 0; i < 12; i++) await new Promise((resolve) => setImmediate(resolve)); };

function page() {
  const listeners = new Set();
  const state = {
    visible: true,
    isVisible: () => state.visible,
    onChange(listener) {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    show(visible) {
      state.visible = visible;
      for (const listener of listeners) listener();
    },
    listeners
  };
  return state;
}

function setup(t, { identity: identityOptions, ...options } = {}) {
  t.mock.timers.enable({ apis: ['setTimeout', 'Date'], now: 1_000_000 });
  const identity = rotatingIdentity(Date.now, identityOptions);
  const storage = memoryStorage();
  const clients = [];
  const open = (more = {}) => {
    const visibility = page();
    const auth = create({ identityUrl: IDENTITY, storage, fetch: identity.fetch, visibility, ...options, ...more });
    clients.push(auth);
    return { auth, visibility };
  };
  t.after(() => clients.forEach((auth) => auth.dispose()));
  const pass = async (ms, step = 5000) => {
    for (let passed = 0; passed < ms; passed += step) {
      t.mock.timers.tick(Math.min(step, ms - passed));
      await settle();
    }
  };
  return { identity, storage, open, pass };
}

const signIn = (auth) => auth.signIn({ username: 'jane', password: 'pw' });

test('by default the token is renewed a minute before it expires, with no call from the app', async (t) => {
  const { identity, open, pass } = setup(t);
  const { auth } = open();
  await signIn(auth);
  await pass(13 * MINUTE);
  assert.equal(identity.refreshes(), 0);
  await pass(MINUTE + 5000);
  assert.equal(identity.refreshes(), 1);
  await pass(14 * MINUTE + 5000);
  assert.equal(identity.refreshes(), 2);
});

test('with beforeExpiry off only getToken renews', async (t) => {
  const { identity, open, pass } = setup(t, { refresh: { beforeExpiry: false } });
  const { auth } = open();
  await signIn(auth);
  await pass(20 * MINUTE);
  assert.equal(identity.refreshes(), 0);
  assert.equal((await auth.getToken()).kind, 'tokenAvailable');
  assert.equal(identity.refreshes(), 1);
});

test('on an interval the token is renewed at start and then every 50 seconds', async (t) => {
  const { identity, open, pass } = setup(t, { refresh: { everySeconds: 50 } });
  const first = open();
  await signIn(first.auth);
  await pass(45_000);
  assert.equal(identity.refreshes(), 0);
  await pass(10_000);
  assert.equal(identity.refreshes(), 1);
  await pass(50_000);
  assert.equal(identity.refreshes(), 2);
  first.auth.dispose();

  open();
  await pass(5000);
  assert.equal(identity.refreshes(), 3);
});

test('an interval that would hammer the server is refused', () => {
  for (const everySeconds of [0, 9, -1, NaN]) {
    assert.throws(() => create({ identityUrl: IDENTITY, storage: memoryStorage(), refresh: { everySeconds } }), TypeError);
  }
});

test('a hidden tab does not renew, and catches up when it is shown', async (t) => {
  const { identity, open, pass } = setup(t, { refresh: { everySeconds: 50 } });
  const { auth, visibility } = open();
  await signIn(auth);
  visibility.show(false);
  await pass(30 * MINUTE, MINUTE);
  assert.equal(identity.refreshes(), 0);
  visibility.show(true);
  await settle();
  assert.equal(identity.refreshes(), 1);
  assert.equal((await auth.getToken()).kind, 'tokenAvailable');
  assert.equal(identity.refreshes(), 1);
});

test('showing a tab with a fresh token sends nothing', async (t) => {
  const { identity, open, pass } = setup(t);
  const { auth, visibility } = open();
  await signIn(auth);
  for (let i = 0; i < 5; i++) {
    visibility.show(false);
    visibility.show(true);
    await pass(5000);
  }
  assert.equal(identity.refreshes(), 0);
});

test('two tabs renew once between them, and both stay signed in for hours', async (t) => {
  const { identity, open, pass } = setup(t);
  const first = open();
  await signIn(first.auth);
  const second = open();
  await pass(3 * 60 * MINUTE, 10_000);
  assert.equal(identity.ended, false);
  assert.ok(identity.refreshes() <= 14, identity.refreshes() + ' refreshes');
  const tokens = await Promise.all([first.auth.getToken(), second.auth.getToken()]);
  assert.equal(tokens[0].token, tokens[1].token);
});

test('two tabs that find the token expired at once send one refresh', async (t) => {
  const { identity, open } = setup(t, { refresh: { beforeExpiry: false } });
  const first = open();
  await signIn(first.auth);
  const second = open();
  t.mock.timers.setTime(Date.now() + 20 * MINUTE);
  const tokens = await Promise.all([first.auth.getToken(), second.auth.getToken()]);
  assert.equal(tokens[0].kind, 'tokenAvailable');
  assert.equal(tokens[0].token, tokens[1].token);
  assert.equal(identity.refreshes(), 1);
});

test('a lost refresh answer is asked for again at once, inside the server\'s grace time', async (t) => {
  const { identity, open, pass } = setup(t);
  const { auth } = open();
  await signIn(auth);
  identity.lose = 1;
  await pass(14 * MINUTE + 5000);
  assert.equal(identity.refreshes(), 2);
  await pass(15 * MINUTE);
  assert.equal(identity.ended, false);
  assert.notEqual(auth.getUser(), null);
});

test('several lost answers keep the session while they fit in the grace time', async (t) => {
  const { identity, open, pass } = setup(t);
  const { auth } = open();
  await signIn(auth);
  identity.lose = 3;
  await pass(14 * MINUTE + 10_000, 1000);
  assert.equal(identity.refreshes(), 4);
  assert.equal(identity.ended, false);
  assert.equal((await auth.getToken()).kind, 'tokenAvailable');
});

test('while Identity is down the timer backs off and keeps the session', async (t) => {
  const { identity, open, pass } = setup(t);
  const { auth } = open();
  await signIn(auth);
  identity.lose = Infinity;
  await pass(14 * MINUTE);
  const before = identity.refreshes();
  await pass(10 * MINUTE, 1000);
  assert.ok(identity.refreshes() - before <= 2 * 16, (identity.refreshes() - before) + ' tries in ten minutes');
  assert.notEqual(auth.getUser(), null);
});

test('a fast device clock does not make the timer loop', async (t) => {
  const { identity, open, pass, storage } = setup(t);
  const past = () => jwt({ exp: 1 });
  storage.setItem('token', JSON.stringify({ Token: past(), RefreshToken: identity.signIn().RefreshToken, Flow: 0, UserData: {} }));
  const real = identity.fetch;
  const fetch = async (url, init) => {
    const answer = await real(url, init);
    const body = JSON.parse(await answer.text());
    if (body.Session) body.Session = { ...body.Session, Token: past(), TokenLifeTimeInSeconds: 1 };
    return { status: answer.status, text: async () => JSON.stringify(body) };
  };
  open({ sessionStore: tokenDtoStore({ storage, now: Date.now }), fetch });
  await pass(5 * MINUTE, 1000);
  assert.ok(identity.refreshes() <= 11, identity.refreshes() + ' refreshes');
});

test('signing out and dispose stop the timer and the listeners', async (t) => {
  const { identity, open, pass } = setup(t);
  const { auth, visibility } = open();
  await signIn(auth);
  await auth.signOut();
  await pass(30 * MINUTE, MINUTE);
  assert.equal(identity.refreshes(), 0);

  await signIn(auth);
  auth.dispose();
  assert.equal(visibility.listeners.size, 0);
  await pass(30 * MINUTE, MINUTE);
  assert.equal(identity.refreshes(), 0);
});
