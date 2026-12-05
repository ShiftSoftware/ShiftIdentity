const test = require('node:test');
const assert = require('node:assert');
const LoginJS = require('../src/login.js');

const documented = ['getUser', 'onUserChange', 'signIn', 'completeMfa', 'signInWithPage', 'handleRedirect', 'signOut', 'getToken'];

test('the client has exactly the documented functions', () => {
  const client = LoginJS.create({ identityUrl: 'https://identity.example.com', appId: 'demo', storageKey: 'demo' });
  assert.deepStrictEqual(Object.keys(client).sort(), [...documented].sort());
});

test('the mocks return the documented shapes', async () => {
  const client = LoginJS.create({});
  assert.strictEqual(client.getUser().username, 'jane.doe');
  assert.strictEqual(typeof client.onUserChange(() => {}), 'function');
  assert.strictEqual((await client.signIn({ username: 'u', password: 'p' })).kind, 'signedIn');
  assert.strictEqual((await client.completeMfa('123456')).kind, 'signedIn');
  assert.strictEqual((await client.handleRedirect()).returnUrl, '/');
  assert.strictEqual((await client.getToken()).kind, 'tokenAvailable');
  assert.strictEqual(await client.signOut({ everywhere: false }), undefined);
});
