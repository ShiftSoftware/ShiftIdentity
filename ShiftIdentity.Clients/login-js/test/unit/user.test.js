import test from 'node:test';
import assert from 'node:assert/strict';
import { client, jwt, memoryStorage, session, tokenDto } from './helpers.js';
import { create } from '../../src/index.ts';

const LOGIN = '/api/identity/v2/login';

test('the user carries the details and every access tree from the token', async () => {
  const access = jwt({ 'ShiftSoftware/TypeAuth/Claims/AccessTree': ['{"a":1}', '{"b":2}'] });
  const { auth } = client({ [LOGIN]: [session(tokenDto({ access }))] });
  const { user } = await auth.signIn({ username: 'jane', password: 'x' });

  assert.deepEqual(user, {
    id: 'u1', username: 'jane', fullName: 'Jane Doe',
    emails: [{ email: 'jane@example.com', isVerified: false }], phones: [], companyType: null,
    accessTrees: ['{"a":1}', '{"b":2}']
  });
});

test('a stored session is the user at start, and survives a new client', async () => {
  const storage = memoryStorage();
  const { auth } = client({ [LOGIN]: [session()] }, { storage });
  await auth.signIn({ username: 'jane', password: 'x' });

  const again = create({ identityUrl: 'https://identity.test', storage, fetch: async () => { throw new Error('no calls'); } });
  assert.equal(again.getUser().username, 'jane');
});

test('listeners hear sign-in and sign-out, not a refresh of the same user', async () => {
  const { auth, time } = client({ [LOGIN]: [session()], '/api/identity/v2/refresh': [session()] });
  const seen = [];
  const unsubscribe = auth.onUserChange((user) => seen.push(user?.username ?? null));

  await auth.signIn({ username: 'jane', password: 'x' });
  time.advance(900_000);
  await auth.getToken();
  await auth.signOut();
  unsubscribe();
  await auth.signIn({ username: 'jane', password: 'x' });

  assert.deepEqual(seen, ['jane', null]);
});

test('signOut clears this device', async () => {
  const { auth, storage } = client({ [LOGIN]: [session()] });
  await auth.signIn({ username: 'jane', password: 'x' });
  assert.notEqual(auth.getUser(), null);

  await auth.signOut();
  assert.equal(auth.getUser(), null);
  assert.equal(storage.items.size, 0);
});

test('create checks its options', () => {
  assert.throws(() => create({}), TypeError);
  assert.throws(() => create({ identityUrl: 'https://x', appId: 5, storage: memoryStorage() }), TypeError);
});

test('storage edited by hand reads as signed out, never as an error', async () => {
  const valid = { accessToken: 'a.e30.s', accessExpiresAt: 2e12, refreshToken: 'r', refreshExpiresAt: null, userData: null, source: 'v2' };
  for (const stored of ['123', '"text"', 'null', '[]', '{not json', '{}', JSON.stringify({ ...valid, accessToken: 5 }),
    JSON.stringify({ ...valid, accessExpiresAt: 'later' }), JSON.stringify({ ...valid, source: 'other' }), JSON.stringify({ ...valid, refreshToken: '' })]) {
    const storage = memoryStorage();
    storage.setItem('loginjs.session', stored);
    const auth = create({ identityUrl: 'https://identity.test', storage, fetch: async () => { throw new Error('no calls'); } });
    assert.equal(auth.getUser(), null, stored);
    assert.deepEqual(await auth.getToken(), { kind: 'signInRequired', reason: 'noSession' }, stored);
  }
});

test('user details edited into the wrong shape give empty values', () => {
  const storage = memoryStorage();
  storage.setItem('loginjs.session', JSON.stringify({
    accessToken: 'a.e30.s', accessExpiresAt: 2e12, refreshToken: 'r', refreshExpiresAt: null, source: 'v2',
    userData: { ID: { x: 1 }, Username: 42, FullName: ['x'], Emails: 123, Phones: 'x', CompanyType: 'big' }
  }));
  const auth = create({ identityUrl: 'https://identity.test', storage });
  assert.deepEqual(auth.getUser(), {
    id: '', username: '', fullName: '', emails: [{ email: '', isVerified: false }], phones: [{ phone: '', isVerified: false }], companyType: null, accessTrees: []
  });
});
