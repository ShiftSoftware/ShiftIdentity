import test from 'node:test';
import assert from 'node:assert/strict';
import { client, refused, session } from './helpers.js';

const V2 = '/api/identity/v2/';
const step = (Step, Purpose, extra = {}) => ({ status: 200, body: { kind: 'challenge', Challenge: { Step, Handle: 'h-' + Step, Purpose, ExpiresAt: '2999-01-01T00:00:00Z', ...extra } } });

test('a forced password change continues on the same operation and reports the change', async () => {
  const { auth, identity } = client({
    [V2 + 'login']: [step(1, 4)],
    [V2 + 'password-change/complete']: [
      { status: 400, body: { kind: 'refused', Code: 9, PasswordFailure: 0 } },
      { status: 200, body: { kind: 'passwordChanged', Continuation: session().body } }
    ]
  });
  assert.deepEqual(await auth.signIn({ username: 'jane', password: 'old' }),
    { kind: 'stepRequired', step: 'passwordChange', purpose: 'passwordChange', canContinue: true });
  assert.deepEqual(await auth.changePassword('x'), { kind: 'refused', reason: 'invalidNewPassword', passwordFailure: 'tooShort' });
  const done = await auth.changePassword('a-long-new-password');
  assert.equal(done.kind, 'signedIn');
  assert.equal(done.passwordChanged, true);
  const [login, first, second] = identity.calls;
  assert.equal(second.headers.Authorization, 'Operation h-1');
  assert.equal(first.body.codeVerifier, second.body.codeVerifier);
  assert.equal(login.body.codeChallenge.length, 43);
});

test('MFA enrollment confirms the password, shows the setup and confirms the code', async () => {
  const setup = { Secret: 'ABC', Uri: 'otpauth://totp/x', Svg: '<svg/>' };
  const { auth, identity } = client({
    [V2 + 'login']: [step(5, 3)],
    [V2 + 'mfa/password']: [step(3, 3, { NewAuthenticator: setup })],
    [V2 + 'mfa/confirm']: [{ status: 200, body: { kind: 'mfaChanged', Continuation: session().body, PasswordAlsoChanged: false } }]
  });
  assert.equal((await auth.signIn({ username: 'jane', password: 'pw' })).step, 'password');
  const enrol = await auth.confirmPassword('pw');
  assert.deepEqual(enrol.authenticator, { secret: 'ABC', uri: 'otpauth://totp/x', svg: '<svg/>' });
  const done = await auth.confirmAuthenticator(' 123456 ');
  assert.equal(done.kind, 'signedIn');
  assert.equal(done.authenticatorChanged, true);
  assert.equal(identity.calls[2].body.code, '123456');
});

test('MFA during a password change goes to the password-change route', async () => {
  const { auth, identity } = client({
    [V2 + 'login']: [step(0, 4)],
    [V2 + 'password-change/mfa']: [step(1, 4)]
  });
  assert.deepEqual(await auth.signIn({ username: 'jane', password: 'pw' }), { kind: 'mfaRequired', purpose: 'passwordChange' });
  assert.equal((await auth.completeMfa('123456')).step, 'passwordChange');
  assert.equal(identity.calls[1].path, V2 + 'password-change/mfa');
});

test('a late answer to an older sign-in changes nothing in the newer one', async () => {
  for (const [late, cancelled] of [[refused(4), ['h-first']], [session(), ['h-first']], [step(1, 4), ['h-first', 'h-1']]]) {
    let answerFirst;
    const { auth, identity, storage } = client({
      [V2 + 'login']: [step(0, 1, { Handle: 'h-first' }), step(0, 1, { Handle: 'h-second' })],
      [V2 + 'login/mfa']: [() => new Promise((resolve) => { answerFirst = () => resolve(late); }), session()],
      [V2 + 'operations/cancel']: [{ status: 200, body: { kind: 'cancelled' } }]
    });
    await auth.signIn({ username: 'jane', password: 'pw' });
    const first = auth.completeMfa('111111');
    await auth.cancelStep();
    await auth.signIn({ username: 'bob', password: 'pw' });
    answerFirst();
    assert.deepEqual(await first, { kind: 'refused', reason: 'noPendingSignIn' });
    assert.equal(auth.getUser(), null);
    assert.equal(storage.getItem('token'), null);
    assert.equal((await auth.completeMfa('222222')).kind, 'signedIn');
    const sent = (path) => identity.calls.filter((call) => call.path === V2 + path).map((call) => call.headers.Authorization.replace('Operation ', ''));
    assert.deepEqual(sent('operations/cancel'), cancelled);
    assert.deepEqual(sent('login/mfa'), ['h-first', 'h-second']);
  }
});

test('a step for another screen, or an expired one, is refused without a request', async () => {
  const { auth, identity, time } = client({ [V2 + 'login']: [step(1, 4, { ExpiresAt: new Date(1_000_000 + 60_000).toISOString() })] });
  await auth.signIn({ username: 'jane', password: 'pw' });
  assert.deepEqual(await auth.confirmAuthenticator('123456'), { kind: 'refused', reason: 'noPendingSignIn' });
  time.advance(61_000);
  assert.deepEqual(await auth.changePassword('new-password'), { kind: 'refused', reason: 'expired' });
  assert.equal(identity.calls.length, 1);
});

test('recovering the authenticator returns to login after the new one is confirmed', async () => {
  const { auth, identity } = client({
    [V2 + 'mfa/recover']: [step(3, 6, { NewAuthenticator: { Secret: 'S', Uri: 'u', Svg: 's' } })],
    [V2 + 'mfa/confirm']: [{ status: 200, body: { kind: 'mfaChanged', Continuation: { kind: 'returnToLogin' } } }]
  });
  const enrol = await auth.recoverAuthenticator({ username: ' jane ', password: 'pw', recoveryCode: ' R-1 ' });
  assert.equal(enrol.purpose, 'mfaRecovery');
  assert.deepEqual(identity.calls[0].body.username, 'jane');
  assert.deepEqual(identity.calls[0].body.recoveryCode, 'R-1');
  assert.deepEqual(await auth.confirmAuthenticator('123456'), { kind: 'returnToLogin', authenticatorChanged: true });
});

test('cancelStep cancels the operation on the server', async () => {
  const { auth, identity } = client({ [V2 + 'login']: [step(1, 4)], [V2 + 'operations/cancel']: [{ status: 200, body: { kind: 'cancelled' } }] });
  await auth.signIn({ username: 'jane', password: 'pw' });
  await auth.cancelStep();
  assert.equal(identity.calls[1].headers.Authorization, 'Operation h-1');
  assert.deepEqual(await auth.changePassword('x'), { kind: 'refused', reason: 'noPendingSignIn' });
});

test('cancelStep says whether the step is really over', async () => {
  const cancel = async (answer) => {
    const { auth } = client({ [V2 + 'login']: [step(1, 4)], [V2 + 'operations/cancel']: [answer] });
    await auth.signIn({ username: 'jane', password: 'pw' });
    return auth.cancelStep();
  };
  assert.equal(await cancel({ status: 200, body: { kind: 'cancelled' } }), true);
  assert.equal(await cancel(refused(4)), false);
  assert.equal(await cancel(() => { throw new TypeError('Failed to fetch'); }), false);
  assert.equal(await client({}).auth.cancelStep(), true);
});

test('wrong codes keep the step; other refusals end it', async () => {
  const { auth } = client({ [V2 + 'login']: [step(0, 1)], [V2 + 'login/mfa']: [refused(1), refused(4)] });
  await auth.signIn({ username: 'jane', password: 'pw' });
  assert.equal((await auth.completeMfa('1')).reason, 'invalidProof');
  assert.equal((await auth.completeMfa('2')).reason, 'expired');
  assert.equal((await auth.completeMfa('3')).reason, 'noPendingSignIn');
});
