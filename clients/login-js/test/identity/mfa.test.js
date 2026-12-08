import test from 'node:test';
import assert from 'node:assert/strict';
import { MFA, PASSWORD, liveClient, mfaCode } from './helpers.js';

test('MFA: mfaRequired, a wrong code is retryable, the right code signs in', async () => {
  const { auth } = liveClient();
  assert.deepEqual(await auth.signIn({ username: MFA, password: PASSWORD }), { kind: 'mfaRequired' });
  assert.equal(auth.getUser(), null);
  assert.deepEqual(await auth.completeMfa('000000'), { kind: 'refused', reason: 'invalidProof' });

  const result = await auth.completeMfa(await mfaCode(MFA));
  assert.equal(result.kind, 'signedIn');
  assert.equal(result.user.username, MFA);
  assert.equal((await auth.getToken()).kind, 'tokenAvailable');
});
