import test from 'node:test';
import assert from 'node:assert/strict';
import { globalOptions, install } from '../../src/global.ts';
import { IDENTITY, fakeIdentity, memoryStorage, tokenDto } from './helpers.js';

function page(options = {}, data = {}) {
  const storage = memoryStorage();
  const identity = fakeIdentity({});
  const visibility = { isVisible: () => false, onChange: () => () => {} };
  const target = { location: { origin: IDENTITY }, loginJsOptions: { storage, fetch: identity.fetch, visibility, ...options } };
  install(target, data);
  return { target, storage };
}

test('auth is created by itself at its first use, for the page origin', () => {
  const { target, storage } = page();
  storage.setItem('token', JSON.stringify(tokenDto()));

  assert.equal(target.getUser().username, 'jane');
  assert.equal(target.auth, target.auth);
});

test('the functions are global and call the same client', async () => {
  const { target, storage } = page();
  storage.setItem('token', JSON.stringify(tokenDto()));

  const result = await target.getToken();

  assert.equal(result.kind, 'tokenAvailable');
  assert.equal(typeof target.signOut, 'function');
  assert.equal(typeof target.authFetch, 'function');
  assert.equal(target.fetch, undefined);
});

test('the script tag sets the options, and the page options win over it', () => {
  const calls = [];
  const { target } = page({ navigate: (url) => calls.push(url), appId: 'orders' }, { identityUrl: 'https://other.test', pageUrl: 'https://pages.test', appId: 'ignored' });

  return target.signInWithPage({ returnUrl: '/list' }).then(() => {
    const url = new URL(calls[0]);
    assert.equal(url.origin, 'https://pages.test');
    assert.match(url.search, /orders/);
  });
});

test('configureAuth changes the options of the next use', () => {
  const { target, storage } = page();
  storage.setItem('token', JSON.stringify(tokenDto()));
  const first = target.auth;

  target.configureAuth({ appId: 'orders' });

  assert.notEqual(target.auth, first);
  assert.equal(target.getUser().username, 'jane');
});

test('it renews every 50 seconds unless the options say otherwise', () => {
  const target = { location: { origin: IDENTITY } };

  assert.deepEqual(globalOptions(target).refresh, { everySeconds: 50 });
  assert.equal(globalOptions(target).identityUrl, IDENTITY);
  assert.deepEqual(globalOptions(target, { refreshSeconds: '120' }).refresh, { everySeconds: 120 });
  assert.deepEqual(globalOptions(target, { refresh: 'off' }).refresh, { beforeExpiry: false });
  assert.deepEqual(globalOptions({ ...target, loginJsOptions: { refresh: { everySeconds: 30 } } }).refresh, { everySeconds: 30 });
});
