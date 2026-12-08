import test from 'node:test';
import assert from 'node:assert/strict';
import wire from '../fixtures/wire.json' with { type: 'json' };
import { IdentityAuthRoutes, IdentityV2Routes } from '../../src/generated/identity.ts';
import { v2 } from '../../src/http.ts';
import { client, memoryStorage } from './helpers.js';

const read = new Set();
const NOT_READ_BY_LOGIN_JS = ['cancelled', 'mfaRecoveryCodeIssued', 'manualPasswordResetIssued', 'adminAccountChanged', 'authenticatorStatus',
  'providerLinks', 'deviceAuthorizationStarted'];
const LOGIN = v2(IdentityV2Routes.login);

for (const [casing, answers] of Object.entries(wire).filter(([name]) => name !== 'source')) {
  const answer = (name) => {
    read.add(name);
    return answers[name];
  };

  test(`${casing}: a session signs in with the user's details`, async () => {
    const { auth } = client({ [LOGIN]: [answer('session')] });
    const result = await auth.signIn({ username: 'jane', password: 'pw' });
    assert.equal(result.kind, 'signedIn');
    assert.deepEqual(result.user, {
      id: 'x8Kq2', username: 'jane', fullName: 'Jane Doe',
      emails: [{ email: 'jane@example.test', isVerified: true }], phones: [{ phone: '+9647700000000', isVerified: false }],
      companyType: null, accessTrees: ['{}']
    });
  });

  test(`${casing}: challenges, refusals and continuations`, async () => {
    const { auth } = client({
      [LOGIN]: [answer('challengeMfa'), answer('challengePasswordChange'), answer('challengeNewMfa'), answer('refusedPassword'),
        answer('refusedUnavailable'), answer('returnToLogin')],
      [v2(IdentityV2Routes.loginMfa)]: [answer('refused'), answer('passwordChanged'), answer('mfaChanged')]
    });
    assert.deepEqual(await auth.signIn({ username: 'jane', password: 'pw' }), { kind: 'mfaRequired' });
    assert.deepEqual(await auth.completeMfa('000000'), { kind: 'refused', reason: 'invalidProof' });
    assert.deepEqual({ ...(await auth.completeMfa('123456')), user: undefined }, { kind: 'signedIn', user: undefined, passwordChanged: true });
    assert.deepEqual(await auth.signIn({ username: 'jane', password: 'pw' }),
      { kind: 'stepRequired', step: 'passwordChange', purpose: 'passwordChange', canContinue: true });
    const enrollment = await auth.signIn({ username: 'jane', password: 'pw' });
    assert.equal(enrollment.step, 'mfaEnrollment');
    assert.equal(enrollment.purpose, 'mfaEnrollment');
    assert.equal(enrollment.authenticator.secret, 'JBSWY3DPEHPK3PXP');
    assert.deepEqual(await auth.signIn({ username: 'jane', password: 'pw' }), { kind: 'refused', reason: 'invalidNewPassword', passwordFailure: 'tooShort' });
    assert.deepEqual(await auth.signIn({ username: 'jane', password: 'pw' }), { kind: 'temporarilyUnavailable', cause: 'server', status: 503 });
    assert.deepEqual(await auth.signIn({ username: 'jane', password: 'pw' }), { kind: 'returnToLogin' });
  });

  test(`${casing}: an MFA change that also changed the password says both`, async () => {
    const { auth } = client({ [LOGIN]: [answer('challengeMfa')], [v2(IdentityV2Routes.loginMfa)]: [answer('mfaChanged')] });
    await auth.signIn({ username: 'jane', password: 'pw' });
    const result = await auth.completeMfa('123456');
    assert.equal(result.kind, 'signedIn');
    assert.equal(result.passwordChanged, true);
    assert.equal(result.authenticatorChanged, true);
  });

  test(`${casing}: security emails and links`, async () => {
    const { auth } = client({
      [v2(IdentityV2Routes.passwordResetRequest)]: [answer('deliveryRequested')],
      [v2(IdentityV2Routes.securityLinkOpen)]: [answer('securityLinkOpened')],
      [v2(IdentityV2Routes.emailVerificationComplete)]: [answer('emailVerificationCompleted')]
    });
    assert.deepEqual(await auth.requestPasswordReset('jane'), { kind: 'emailRequested' });
    const link = await auth.openSecurityLink({ grant: 'g', purpose: 'passwordResetEmail' });
    assert.equal(link.kind, 'linkOpened');
    assert.equal(link.handle, 'page-handle');
    assert.deepEqual(await auth.completeEmailVerification('page-handle'), { kind: 'emailVerified', redirectUrl: 'https://app.example.test/' });
  });

  test(`${casing}: device codes and sign-in providers`, async () => {
    const { auth } = client({
      [v2(IdentityV2Routes.device, { userCode: 'BCDFGHJK' })]: [answer('deviceAuthorization')],
      [v2(IdentityV2Routes.providers)]: [answer('providers')],
      [v2(IdentityV2Routes.providersStart, { provider: 'microsoft' })]: [answer('providerRedirect')]
    }, { navigate: () => {} });
    const device = await auth.readDevice('BCDF-GHJK');
    assert.equal(device.state, 'pending');
    assert.equal(device.clientName, 'Service Screen');
    assert.deepEqual(await auth.getProviders(), { microsoft: true, google: true, microsoftDomains: ['example.test'] });
    assert.deepEqual(await auth.signInWithProvider('microsoft'), { kind: 'redirecting' });
  });

  test(`${casing}: the app-code handoff on the legacy routes`, async () => {
    const storage = memoryStorage();
    const { auth } = client({
      ['/' + IdentityAuthRoutes.tokenWithAppIdOnly]: [answer('legacyRefused'), answer('legacyToken')],
      ['/' + IdentityAuthRoutes.authCode]: [answer('appCode')]
    }, { storage });
    storage.setItem('loginjs.session.redirect', 'verifier');
    assert.deepEqual(await auth.handleRedirect('http://app.test/Auth/Token?AuthCode=abc'),
      { kind: 'refused', reason: 'invalidCode', serverMessage: 'Failed to generate the token' });
    storage.setItem('loginjs.session.redirect', 'verifier');
    assert.equal((await auth.handleRedirect('http://app.test/Auth/Token?AuthCode=abc')).kind, 'signedIn');
    const code = await auth.createAppCode({ appId: 'demo-app', codeChallenge: 'C', returnUrl: 'orders' });
    assert.equal(code.callbackUrl, 'https://app.example.test/Auth/Token?AuthCode=6f9619ff-8b86-d011-b42d-00c04fc964ff&ReturnUrl=orders');
  });
}

test('every answer the server can send is read here or listed as not read by Login JS', () => {
  const names = Object.keys(wire.camelCase);
  assert.deepEqual(names.filter((name) => !read.has(name) && !NOT_READ_BY_LOGIN_JS.includes(name)), []);
  assert.deepEqual(Object.keys(wire.PascalCase), names);
});
