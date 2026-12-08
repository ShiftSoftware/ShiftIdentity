import test from 'node:test';
import assert from 'node:assert/strict';
import { PASSWORD, USERNAME, api, identityToken, liveClient, nextTotp, pkcePair } from './helpers.js';

test('MFA: mfaRequired, a wrong code is retryable, the right code signs in', { timeout: 180000 }, async () => {
  const { token } = await identityToken();
  const { verifier, challenge } = pkcePair();
  const start = await api('/api/identity/v2/mfa/start', { codeChallenge: challenge, replace: false }, token);
  assert.equal(start.body?.kind, 'challenge', JSON.stringify(start.body));
  const password = await api('/api/identity/v2/mfa/password', { currentPassword: PASSWORD, codeVerifier: verifier }, start.body.Challenge.Handle, 'Operation');
  const secret = password.body.Challenge.NewAuthenticator.Secret;
  let used = await nextTotp(secret);
  const confirm = await api('/api/identity/v2/mfa/confirm', { code: used, codeVerifier: verifier }, password.body.Challenge.Handle, 'Operation');
  assert.equal(confirm.body?.kind, 'mfaChanged', JSON.stringify(confirm.body));

  const { auth } = liveClient();
  try {
    assert.deepEqual(await auth.signIn({ username: USERNAME, password: PASSWORD }), { kind: 'mfaRequired' });
    assert.equal(auth.getUser(), null);
    assert.deepEqual(await auth.completeMfa('000000'), { kind: 'refused', reason: 'invalidProof' });

    used = await nextTotp(secret, used);
    const result = await auth.completeMfa(used);
    assert.equal(result.kind, 'signedIn');
    assert.equal(result.user.username, USERNAME);
    assert.equal((await auth.getToken()).kind, 'tokenAvailable');
  } finally {
    const signedIn = await auth.getToken();
    let current = signedIn.token;
    if (signedIn.kind !== 'tokenAvailable') ({ token: current, code: used } = await identityTokenWithMfa(secret, used));
    used = await nextTotp(secret, used);
    const off = await api('/api/identity/v2/mfa/turn-off', { code: used }, current);
    assert.ok(off.status < 300, 'turning MFA off failed: ' + JSON.stringify(off.body));
  }
});

async function identityTokenWithMfa(secret, used) {
  const { verifier, challenge } = pkcePair();
  const login = await api('/api/identity/v2/login', { username: USERNAME, password: PASSWORD, codeChallenge: challenge });
  const code = await nextTotp(secret, used);
  const mfa = await api('/api/identity/v2/login/mfa', { code, codeVerifier: verifier }, login.body.Challenge.Handle, 'Operation');
  return { token: mfa.body.Session.Token, code };
}
