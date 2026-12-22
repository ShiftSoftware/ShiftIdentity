import test from 'node:test';
import assert from 'node:assert/strict';
import { globalOptions, install } from '../../src/global.ts';
import { IDENTITY, fakeIdentity, memoryStorage, tokenDto } from './helpers.js';

function page(options = {}, data = {}) {
  const storage = memoryStorage();
  const identity = fakeIdentity({});
  const visibility = { isVisible: () => false, onChange: () => () => {} };
  const target = { location: { origin: IDENTITY }, shiftAuthOptions: { storage, fetch: identity.fetch, visibility, ...options } };
  install(target, data);
  return { target, storage };
}

test('shiftAuth is the only global, and its client is created by itself at the first use', async () => {
  const { target, storage } = page();
  storage.setItem('token', JSON.stringify(tokenDto()));

  assert.deepEqual(Object.keys(target).sort(), ['location', 'shiftAuth', 'shiftAuthOptions']);
  assert.equal(target.shiftAuth.getUser().username, 'jane');
  assert.equal((await target.shiftAuth.getToken()).kind, 'tokenAvailable');
  assert.equal(typeof target.shiftAuth.signOut, 'function');
  assert.equal(typeof target.shiftAuth.fetch, 'function');
});

test('the script tag sets the options, and the page options win over it', async () => {
  const calls = [];
  const { target } = page({ navigate: (url) => calls.push(url), appId: 'orders' }, { identityUrl: 'https://other.test', pageUrl: 'https://pages.test', appId: 'ignored' });

  await target.shiftAuth.signInWithPage({ returnUrl: '/list' });

  const url = new URL(calls[0]);
  assert.equal(url.origin, 'https://pages.test');
  assert.match(url.search, /orders/);
});

test('configure changes the options of the next use', async () => {
  const calls = [];
  const { target } = page({ navigate: (url) => calls.push(url), appId: 'first' });
  await target.shiftAuth.signInWithPage();

  target.shiftAuth.configure({ appId: 'second' });
  await target.shiftAuth.signInWithPage();

  assert.match(new URL(calls[0]).search, /first/);
  assert.match(new URL(calls[1]).search, /second/);
});

test('it renews every 50 seconds unless the options say otherwise', () => {
  const target = { location: { origin: IDENTITY } };

  assert.deepEqual(globalOptions(target).refresh, { everySeconds: 50 });
  assert.equal(globalOptions(target).identityUrl, IDENTITY);
  assert.deepEqual(globalOptions(target, { refreshSeconds: '120' }).refresh, { everySeconds: 120 });
  assert.deepEqual(globalOptions(target, { refresh: 'off' }).refresh, { beforeExpiry: false });
  assert.deepEqual(globalOptions({ ...target, shiftAuthOptions: { refresh: { everySeconds: 30 } } }).refresh, { everySeconds: 30 });
});
