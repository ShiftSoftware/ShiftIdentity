import test from 'node:test';
import assert from 'node:assert/strict';
import { TokenError } from '../../src/index.ts';
import { client, fakeIdentity, jwt, refused, session, tokenDto } from './helpers.js';

const LOGIN = '/api/identity/v2/login';
const REFRESH = '/api/identity/v2/refresh';
const API = 'https://api.test/orders';

function setup(routes, apiAnswers) {
  const identity = fakeIdentity(routes);
  const api = [];
  const fetch = async (input, init) => {
    if (typeof input === 'string') return identity.fetch(input, init);
    api.push({ url: input.url, method: input.method, authorization: input.headers.get('Authorization'), body: await input.text() });
    return new Response(null, { status: apiAnswers.shift() ?? 200 });
  };
  const setup = client({}, { fetch });
  return { ...setup, identity, api };
}

async function signIn(auth) {
  return auth.signIn({ username: 'jane', password: 'x' });
}

test('fetch sends the access token and returns the response', async () => {
  const access = jwt({ jti: 'first' });
  const { auth, api } = setup({ [LOGIN]: [session(tokenDto({ access }))] }, [200]);
  await signIn(auth);

  const response = await auth.fetch(API, { method: 'POST', body: '{"id":1}' });
  assert.equal(response.status, 200);
  assert.deepEqual(api, [{ url: API, method: 'POST', authorization: 'Bearer ' + access, body: '{"id":1}' }]);
});

test('a 401 renews the session once and sends the request again with the new token', async () => {
  const first = jwt({ jti: 'first' });
  const second = jwt({ jti: 'second' });
  const { auth, api, identity } = setup({
    [LOGIN]: [session(tokenDto({ access: first }))],
    [REFRESH]: [session(tokenDto({ access: second, refresh: 'refresh-2' }))]
  }, [401, 200]);
  await signIn(auth);

  const response = await auth.fetch(API, { method: 'PUT', body: 'again' });
  assert.equal(response.status, 200);
  assert.deepEqual(api.map((call) => [call.authorization, call.body]), [['Bearer ' + first, 'again'], ['Bearer ' + second, 'again']]);
  assert.equal(identity.calls.filter((call) => call.path === REFRESH).length, 1);
});

test('a 401 whose renewal is refused returns the 401 and signs out', async () => {
  const { auth, api } = setup({ [LOGIN]: [session()], [REFRESH]: [refused(2)] }, [401]);
  await signIn(auth);

  const response = await auth.fetch(API);
  assert.equal(response.status, 401);
  assert.equal(api.length, 1);
  assert.equal(auth.getUser(), null);
});

test('without a session fetch rejects with a TokenError and sends nothing', async () => {
  const { auth, api } = setup({}, []);
  const error = await auth.fetch(API).catch((caught) => caught);
  assert.ok(error instanceof TokenError);
  assert.deepEqual(error.result, { kind: 'signInRequired', reason: 'noSession' });
  assert.equal(api.length, 0);
});
