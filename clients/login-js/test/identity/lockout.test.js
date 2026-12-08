import test from 'node:test';
import assert from 'node:assert/strict';
import { PASSWORD, SQL_DATABASE, USERNAME, liveClient, sql } from './helpers.js';

test('too many wrong passwords lock the account, even for the right one', { skip: !SQL_DATABASE && 'set LOGINJS_SQL_DATABASE to the host database' }, async () => {
  const { auth } = liveClient();
  try {
    let last;
    for (let attempt = 0; attempt < 11; attempt++) last = await auth.signIn({ username: USERNAME, password: 'wrong-' + attempt });
    assert.deepEqual(last, { kind: 'refused', reason: 'attemptsExhausted' });
    assert.deepEqual(await auth.signIn({ username: USERNAME, password: PASSWORD }), { kind: 'refused', reason: 'attemptsExhausted' });
  } finally {
    sql("UPDATE s SET FailedProofs = 0, FailureWindowStart = NULL FROM ShiftIdentity.UserSecurityStates s JOIN ShiftIdentity.Users u ON u.ID = s.UserID WHERE u.Username = '" + USERNAME.replace(/'/g, "''") + "'");
  }
  assert.equal((await auth.signIn({ username: USERNAME, password: PASSWORD })).kind, 'signedIn');
});
