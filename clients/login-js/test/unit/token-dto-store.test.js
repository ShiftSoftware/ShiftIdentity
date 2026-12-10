import test from 'node:test';
import assert from 'node:assert/strict';
import { tokenDtoStore } from '../../src/index.ts';
import { client, jwt, memoryStorage, session, tokenDto } from './helpers.js';

test('the TokenDTO store writes the shape Blazor reads, and reads it back', async () => {
  const storage = memoryStorage();
  const sessionStore = tokenDtoStore({ storage, now: () => 1_000_000 });
  const body = tokenDto({ access: jwt({ sub: '1', exp: 1900 }) });
  body.UserData = { id: 'u1', username: 'jane', fullName: 'Jane', emails: [{ email: 'j@x.test', isVerified: true }], phones: null };
  const { auth } = client({ '/api/identity/v2/login': [session(body)] }, { sessionStore });
  await auth.signIn({ username: 'jane', password: 'pw' });

  const saved = JSON.parse(storage.getItem('token'));
  assert.deepEqual(Object.keys(saved), ['Token', 'TokenLifeTimeInSeconds', 'RefreshToken', 'RefreshTokenLifeTimeInSeconds', 'Flow', 'UserData']);
  assert.equal(saved.Flow, 0);
  assert.deepEqual(saved.UserData, { ID: 'u1', Username: 'jane', FullName: 'Jane', Emails: [{ Email: 'j@x.test', IsVerified: true }], Phones: null });
  const read = sessionStore.read();
  assert.equal(read.accessExpiresAt, 1_900_000);
  assert.equal(auth.getUser().username, 'jane');
});

test('the TokenDTO store reads a session Blazor wrote, and ignores restricted ones', () => {
  const storage = memoryStorage();
  const sessionStore = tokenDtoStore({ storage });
  storage.setItem('token', JSON.stringify(tokenDto()));
  assert.equal(sessionStore.read().refreshToken, 'refresh-1');
  storage.setItem('token', JSON.stringify({ ...tokenDto(), Flow: 2 }));
  assert.equal(sessionStore.read(), null);
  storage.setItem('token', JSON.stringify(tokenDto({ access: jwt({ shift_schema: '1' }) })));
  assert.equal(sessionStore.read(), null);
  storage.setItem('token', '{nope');
  assert.equal(sessionStore.read(), null);
});
