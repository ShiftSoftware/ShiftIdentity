import { IDENTITY, OLD_REFRESH, jwt } from './helpers.js';

const V2 = '/api/identity/v2/';

// Refresh as a server that rotates refresh tokens does it: the replaced token gives the same new token again for ten
// seconds, and using it later ends the session.
export function rotatingIdentity(now, { lifetime = 900, logoutRoute = true } = {}) {
  let session = null;
  let issued = 0;
  const calls = [];
  const state = { calls, lose: 0, get ended() { return session === null; }, refreshes: () => calls.filter((path) => path === 'refresh').length };

  const token = () => ({
    Token: jwt({ jti: 'access-' + ++issued, exp: Math.floor(now() / 1000) + lifetime }),
    TokenLifeTimeInSeconds: lifetime,
    RefreshToken: session.current,
    RefreshTokenLifeTimeInSeconds: 2592000,
    Flow: 0,
    UserData: { ID: 'u1', Username: 'jane', FullName: 'Jane' }
  });

  function renew(refreshToken) {
    if (session && refreshToken === session.current) {
      session = { previous: session.current, current: 'refresh-' + (session.number + 1), number: session.number + 1, rotatedAt: now() };
    } else if (session && refreshToken === session.previous) {
      if (now() - session.rotatedAt > 10_000) session = null;
    } else {
      return { status: 400, body: { kind: 'refused', Code: 2 } };
    }
    return session ? { status: 200, body: { kind: 'session', Session: token() } } : { status: 400, body: { kind: 'refused', Code: 2 } };
  }

  state.signIn = () => {
    session = { previous: null, current: 'refresh-1', number: 1, rotatedAt: 0 };
    return token();
  };
  state.renew = renew;
  state.fetch = async (url, init) => {
    if (url === IDENTITY + OLD_REFRESH) return { status: 400, text: async () => '{}' };
    const path = url.slice((IDENTITY + V2).length);
    const body = JSON.parse(init.body);
    calls.push(path);
    let answer;
    if (path === 'login') answer = { status: 200, body: { kind: 'session', Session: state.signIn() } };
    else if (path === 'refresh') answer = renew(body.refreshToken);
    else if (path === 'logout' && logoutRoute) {
      const known = session && [session.current, session.previous].includes(body.refreshToken);
      if (known) session = null;
      answer = { status: 200, body: { kind: 'devicesSignedOut', Count: known ? 1 : 0 } };
    } else answer = { status: 404, body: null };
    await new Promise((resolve) => setImmediate(resolve));
    if (path === 'refresh' && state.lose > 0) {
      state.lose -= 1;
      throw new TypeError('Failed to fetch');
    }
    return { status: answer.status, text: async () => JSON.stringify(answer.body) };
  };
  return state;
}
