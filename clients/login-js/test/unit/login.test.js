import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { challenge, client, jwt, refused, session } from './helpers.js';

const LOGIN = '/api/identity/v2/login';
const MFA = '/api/identity/v2/login/mfa';

test('signIn sends a 43-character challenge and signs in', async () => {
  const { auth, identity } = client({ [LOGIN]: [session()] });
  const result = await auth.signIn({ username: 'jane', password: 'secret' });

  assert.equal(result.kind, 'signedIn');
  assert.equal(result.user.username, 'jane');
  assert.equal(auth.getUser().fullName, 'Jane Doe');
  assert.equal(identity.calls[0].body.codeChallenge.length, 43);
});

test('signIn with MFA keeps the handle and proves the same verifier', async () => {
  const { auth, identity } = client({ [LOGIN]: [challenge(0, 'handle-1')], [MFA]: [refused(1), session()] });

  assert.deepEqual(await auth.signIn({ username: 'jane', password: 'secret' }), { kind: 'mfaRequired' });
  assert.equal(auth.getUser(), null);
  assert.deepEqual(await auth.completeMfa('000000'), { kind: 'refused', reason: 'invalidProof' });
  assert.equal((await auth.completeMfa(' 123456 ')).kind, 'signedIn');

  const [login, wrong, right] = identity.calls;
  assert.equal(right.headers.Authorization, 'Operation handle-1');
  assert.equal(right.body.code, '123456');
  assert.equal(wrong.body.codeVerifier, right.body.codeVerifier);
  const expected = createHash('sha256').update(right.body.codeVerifier).digest('base64url');
  assert.equal(login.body.codeChallenge, expected);
});

test('an unfinished MFA step is cancelled on the server', async () => {
  const CANCEL = '/api/identity/v2/operations/cancel';
  const { auth, identity } = client({ [LOGIN]: [challenge(0, 'h1'), challenge(0, 'h2')], [CANCEL]: [{ status: 200, body: { kind: 'cancelled' } }] });
  await auth.signIn({ username: 'jane', password: 'secret' });
  await auth.signIn({ username: 'jane', password: 'secret' });
  await auth.signOut();

  const cancels = identity.calls.filter((call) => call.path === CANCEL);
  assert.deepEqual(cancels.map((call) => call.headers.Authorization), ['Operation h1', 'Operation h2']);
  assert.equal(createHash('sha256').update(cancels[0].body.codeVerifier).digest('base64url'), identity.calls[0].body.codeChallenge);
  assert.deepEqual(await auth.completeMfa('1'), { kind: 'refused', reason: 'noPendingSignIn' });
});

test('completeMfa without a pending sign-in is refused', async () => {
  const { auth } = client({});
  assert.deepEqual(await auth.completeMfa('123456'), { kind: 'refused', reason: 'noPendingSignIn' });
});

test('a locked MFA operation ends the pending sign-in', async () => {
  const { auth } = client({ [LOGIN]: [challenge(0, 'h')], [MFA]: [refused(5)] });
  await auth.signIn({ username: 'jane', password: 'secret' });
  assert.deepEqual(await auth.completeMfa('1'), { kind: 'refused', reason: 'attemptsExhausted' });
  assert.deepEqual(await auth.completeMfa('2'), { kind: 'refused', reason: 'noPendingSignIn' });
});

test('other steps answer stepRequired, with whether they can continue', async () => {
  for (const [step, name, handle] of [[1, 'passwordChange', 'h'], [3, 'mfaEnrollment', 'h'], [2, 'mfaRecovery', null], [4, 'emailVerification', null]]) {
    const { auth } = client({ [LOGIN]: [challenge(step, handle)] });
    assert.deepEqual(await auth.signIn({ username: 'jane', password: 'secret' }),
      { kind: 'stepRequired', step: name, purpose: 'login', canContinue: handle !== null });
  }
});

test('refusals name the reason', async () => {
  for (const [code, reason] of [[1, 'invalidProof'], [5, 'attemptsExhausted'], [6, 'accountUnavailable'], [21, 'passwordSignInDisabled']]) {
    const { auth } = client({ [LOGIN]: [refused(code)] });
    assert.deepEqual(await auth.signIn({ username: 'jane', password: 'x' }), { kind: 'refused', reason });
  }
});

test('refusals pass on what the server said', async () => {
  const weak = { status: 400, body: { kind: 'refused', Code: 9, PasswordFailure: 0, Error: 'Password is too short.' } };
  const { auth } = client({ [LOGIN]: [weak] });
  assert.deepEqual(await auth.signIn({ username: 'jane', password: 'x' }), {
    kind: 'refused',
    reason: 'invalidNewPassword',
    serverMessage: 'Password is too short.',
    passwordFailure: 'tooShort'
  });
});

test('a down or unreachable server is temporarilyUnavailable, with the cause', async () => {
  const cases = [
    ['network', { cause: 'network' }],
    [refused(8, 503), { cause: 'server', status: 503 }],
    [{ status: 502, body: null }, { cause: 'server', status: 502 }],
    [refused(8, 200), { cause: 'server', status: 200 }]
  ];
  for (const [answer, why] of cases) {
    const { auth } = client({ [LOGIN]: [answer] });
    assert.deepEqual(await auth.signIn({ username: 'jane', password: 'x' }), { kind: 'temporarilyUnavailable', ...why });
  }
});

test('a server that does not answer in 30 seconds is a timeout', async (t) => {
  t.mock.timers.enable({ apis: ['setTimeout'] });
  const { auth, identity } = client({ [LOGIN]: ['hang'] });
  const result = auth.signIn({ username: 'jane', password: 'x' });
  while (identity.calls.length === 0) await new Promise((resolve) => setImmediate(resolve));
  t.mock.timers.tick(30_000);
  assert.deepEqual(await result, { kind: 'temporarilyUnavailable', cause: 'timeout' });
});

test('camelCase hosts work too', async () => {
  const camel = { kind: 'session', session: { token: jwt({}), tokenLifeTimeInSeconds: 60, refreshToken: 'r', flow: 0, userData: { username: 'kim' } } };
  const { auth } = client({ [LOGIN]: [{ status: 200, body: camel }] });
  assert.equal((await auth.signIn({ username: 'kim', password: 'x' })).user.username, 'kim');
});

test('signIn rejects missing credentials', async () => {
  const { auth } = client({});
  await assert.rejects(auth.signIn({ username: 'jane' }), TypeError);
});
