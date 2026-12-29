import test from 'node:test';
import assert from 'node:assert/strict';
import { client, refused } from './helpers.js';

const V2 = '/api/identity/v2/';
const delivered = { status: 202, body: { kind: 'deliveryRequested' } };

test('password reset and email verification requests send the identifier and language', async () => {
  const { auth, identity } = client({ [V2 + 'password-reset/request']: [delivered], [V2 + 'email-verification/request']: [delivered] }, { language: 'ar-IQ' });
  assert.deepEqual(await auth.requestPasswordReset(' jane '), { kind: 'emailRequested' });
  assert.deepEqual(await auth.requestEmailVerification('jane@example.com'), { kind: 'emailRequested' });
  assert.deepEqual(identity.calls[0].body, { identifier: 'jane', language: 'ar-IQ' });
});

test('one email request can have its own language', async () => {
  const { auth, identity } = client({ [V2 + 'password-reset/request']: [delivered, delivered] }, { language: 'ar-IQ' });
  await auth.requestPasswordReset('jane', { language: 'ru-RU' });
  await auth.requestPasswordReset('jane', {});
  assert.deepEqual(identity.calls.map((call) => call.body.language), ['ru-RU', 'ar-IQ']);
  await assert.rejects(auth.requestPasswordReset('jane', { language: 7 }), TypeError);
});

test('a 503 email request is temporarily unavailable', async () => {
  const { auth } = client({ [V2 + 'password-reset/request']: [refused(8, 503)] });
  assert.deepEqual(await auth.requestPasswordReset('jane'), { kind: 'temporarilyUnavailable', cause: 'server', status: 503 });
});

test('a reset link opens, then sets the new password', async () => {
  const { auth, identity } = client({
    [V2 + 'security-link/open']: [{ status: 200, body: { kind: 'securityLinkOpened', PageHandle: 'p1', MaskedTarget: 'j***@example.com', Purpose: 7, ExpiresAt: '2999-01-01T00:00:00Z' } }],
    [V2 + 'password-reset/complete']: [{ status: 400, body: { kind: 'refused', Code: 9, PasswordFailure: 4 } }, { status: 200, body: { kind: 'returnToLogin' } }]
  });
  const opened = await auth.openSecurityLink({ grant: 'g', purpose: 'passwordResetEmail' });
  assert.deepEqual(opened, { kind: 'linkOpened', handle: 'p1', maskedTarget: 'j***@example.com', purpose: 'passwordResetEmail', expiresAt: '2999-01-01T00:00:00Z' });
  assert.deepEqual(identity.calls[0].body, { grant: 'g', purpose: 7 });
  assert.equal((await auth.completePasswordReset('p1', 'same')).passwordFailure, 'sameAsCurrent');
  assert.deepEqual(await auth.completePasswordReset('p1', 'new-password'), { kind: 'passwordReset' });
});

test('a link opened for another purpose is refused', async () => {
  const { auth } = client({ [V2 + 'security-link/open']: [{ status: 200, body: { kind: 'securityLinkOpened', PageHandle: 'p1', Purpose: 9, ExpiresAt: '2999-01-01T00:00:00Z' } }] });
  assert.equal((await auth.openSecurityLink({ grant: 'g', purpose: 'passwordResetEmail' })).reason, 'invalidGrant');
});

test('email verification completes with the redirect address', async () => {
  const { auth } = client({ [V2 + 'email-verification/complete']: [{ status: 200, body: { kind: 'emailVerificationCompleted', RedirectUrl: 'https://app.test/' } }] });
  assert.deepEqual(await auth.completeEmailVerification('p1'), { kind: 'emailVerified', redirectUrl: 'https://app.test/' });
});
