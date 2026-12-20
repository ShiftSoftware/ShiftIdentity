// A ShiftIdentity that lives in the page. Its answers are the server's own, recorded from the C# types in
// test/fixtures/wire.json; which one it gives depends on the username, so every sign-in step can be tried.
import { AuthenticationFailure, PasswordPolicyFailure } from '/dist/generated/identity.js';

export const DEMO_IDENTITY = 'https://identity.example.test';
export const DEMO_API = 'https://api.example.test';

export const ACCOUNTS = [
  { username: 'jane', does: 'Signs in at once' },
  { username: 'mfa', does: 'Asks for an authenticator code: 123456' },
  { username: 'change', does: 'Must choose a new password first' },
  { username: 'enroll', does: 'Sets up an authenticator app, code 123456' },
  { username: 'locked', does: 'Has used up its tries' },
  { username: 'offline', does: 'Identity cannot be reached' }
];
export const WRONG_PASSWORD = 'wrong';
export const CODE = '123456';

const wire = (await (await fetch('/test/fixtures/wire.json')).json()).camelCase;
const copy = (name) => structuredClone(wire[name]);

const base64url = (text) => btoa(text).replaceAll('+', '-').replaceAll('/', '_').replace(/=+$/, '');
const names = { jane: 'Jane Doe', mfa: 'Mina Faraj', change: 'Chang Liu', enroll: 'Enrique Ross' };
const titleCase = (text) => text.replace(/(^|[\s._-])(\w)/g, (_, gap, letter) => (gap ? ' ' : '') + letter.toUpperCase());

function qrSvg() {
  const size = 25;
  const finder = (x, y, left, top) => {
    const ring = Math.max(Math.abs(x - left - 3), Math.abs(y - top - 3));
    return ring <= 3 && (ring === 3 || ring <= 1);
  };
  let path = '';
  for (let y = 0; y < size; y++) {
    for (let x = 0; x < size; x++) {
      const corner = [[0, 0], [size - 7, 0], [0, size - 7]].find(([l, t]) => x >= l - 1 && x <= l + 7 && y >= t - 1 && y <= t + 7);
      const dark = corner ? finder(x, y, corner[0], corner[1]) : (x * 7 + y * 13 + x * y * 3) % 5 < 2;
      if (dark) path += `M${x} ${y}h1v1h-1z`;
    }
  }
  return `<svg xmlns="http://www.w3.org/2000/svg" viewBox="-2 -2 ${size + 4} ${size + 4}" shape-rendering="crispEdges"><path fill="#fff" d="M-2-2h${size + 4}v${size + 4}h-${size + 4}z"/><path d="${path}"/></svg>`;
}

export function demoIdentity({ latency = 350, tokenSeconds = 900, onRequest = () => {} } = {}) {
  const settings = { latency, tokenSeconds };
  const pending = new Map();
  let issued = 0;

  function session(username) {
    const body = copy('session').body;
    const now = Math.floor(Date.now() / 1000);
    const claims = {
      sub: String(1000 + username.length),
      shift_schema: '2',
      shift_purpose: 'access',
      iat: now,
      exp: now + settings.tokenSeconds,
      jti: 'demo-' + (++issued),
      'ShiftSoftware/TypeAuth/Claims/AccessTree': ['{"orders":["Read","Write"]}', '{"reports":["Read"]}']
    };
    Object.assign(body.session, {
      token: base64url('{"alg":"none"}') + '.' + base64url(JSON.stringify(claims)) + '.demo',
      tokenLifeTimeInSeconds: settings.tokenSeconds,
      refreshToken: username + '.' + issued
    });
    Object.assign(body.session.userData, {
      username,
      fullName: names[username] ?? titleCase(username),
      emails: [{ email: username + '@example.test', isVerified: true }]
    });
    return { status: 200, body };
  }

  const refused = (code, passwordFailure) => {
    const answer = copy('refused');
    answer.body.code = AuthenticationFailure[code];
    if (passwordFailure) answer.body.passwordFailure = PasswordPolicyFailure[passwordFailure];
    return answer;
  };

  function challenge(name, username, change) {
    const answer = copy(name);
    const handle = 'demo-handle-' + (++issued);
    answer.body.challenge.handle = handle;
    answer.body.challenge.expiresAt = new Date(Date.now() + 5 * 60_000).toISOString();
    change?.(answer.body.challenge);
    pending.set(handle, username);
    return answer;
  }

  const userOf = (headers) => pending.get(/^Operation (.+)$/.exec(headers.get('Authorization') ?? '')?.[1]) ?? 'jane';

  const routes = {
    login({ username = '', password = '' }) {
      const name = username.trim().toLowerCase();
      if (!name || !password) return refused('invalidProof');
      if (name === 'offline') return 'offline';
      if (name === 'locked') return refused('attemptsExhausted');
      if (password === WRONG_PASSWORD) return refused('invalidProof');
      if (name === 'mfa') return challenge('challengeMfa', name);
      if (name === 'change') return challenge('challengePasswordChange', name);
      if (name === 'enroll') return challenge('challengeNewMfa', name, (body) => { body.newAuthenticator.svg = qrSvg(); });
      return session(name);
    },
    'login/mfa': (request, headers) => request.code === CODE ? session(userOf(headers)) : refused('invalidProof'),
    'mfa/confirm': (request, headers) => {
      if (request.code !== CODE) return refused('invalidProof');
      const answer = copy('mfaChanged');
      answer.body.passwordAlsoChanged = false;
      answer.body.continuation = session(userOf(headers)).body;
      return answer;
    },
    'password-change/complete': (request, headers) => {
      const password = request.newPassword ?? '';
      if (password.length < 15) return refused('invalidNewPassword', 'tooShort');
      const answer = copy('passwordChanged');
      answer.body.continuation = session(userOf(headers)).body;
      return answer;
    },
    refresh: (request) => session(String(request.refreshToken ?? 'jane').split('.')[0]),
    logout: () => copy('devicesSignedOut'),
    providers: () => copy('providers'),
    'providers/microsoft/start': () => copy('providerRedirect'),
    'providers/google/start': () => copy('providerRedirect'),
    'operations/cancel': () => copy('cancelled'),
    'password-reset/request': () => copy('deliveryRequested'),
    'email-verification/request': () => copy('deliveryRequested'),
    'app-code': () => copy('appCode')
  };

  function api(path, headers) {
    const token = /^Bearer (.+)$/.exec(headers.get('Authorization') ?? '')?.[1];
    if (!token) return { status: 401, body: { error: 'No token' } };
    const claims = JSON.parse(atob(token.split('.')[1].replaceAll('-', '+').replaceAll('_', '/')));
    if (claims.exp * 1000 < Date.now()) return { status: 401, body: { error: 'Token expired' } };
    if (path === '/orders') {
      return { status: 200, body: [
        { id: 'SO-1042', customer: 'Northwind', total: 'demo', status: 'Packed' },
        { id: 'SO-1043', customer: 'Contoso', total: 'demo', status: 'Shipped' }
      ] };
    }
    return { status: 404, body: { error: 'Not found' } };
  }

  async function demoFetch(input, init = {}) {
    const request = new Request(input, init);
    const url = new URL(request.url);
    const isIdentity = url.origin === DEMO_IDENTITY && url.pathname.startsWith('/api/');
    const isApi = url.origin === DEMO_API;
    if (!isIdentity && !isApi) return fetch(input, init);

    const started = performance.now();
    const text = request.method === 'GET' ? '' : await request.text();
    let sent;
    try { sent = text ? JSON.parse(text) : undefined; } catch { sent = text; }
    const route = url.pathname.replace(/^\/api\/identity\/v2\//, '');
    await new Promise((resolve) => setTimeout(resolve, settings.latency));

    let answer;
    if (isApi) answer = api(url.pathname, request.headers);
    else if (url.pathname === '/api/Auth/Refresh') answer = { status: 400, body: {} };
    else answer = routes[route]?.(sent ?? {}, request.headers) ?? { status: 404, body: {} };

    const entry = { method: request.method, url: url.href, path: url.pathname, sent, ms: 0 };
    if (answer === 'offline') {
      onRequest({ ...entry, status: 0, answer: 'No connection', ms: Math.round(performance.now() - started) });
      throw new TypeError('Failed to fetch');
    }
    onRequest({ ...entry, status: answer.status, answer: answer.body, ms: Math.round(performance.now() - started) });
    return new Response(JSON.stringify(answer.body), { status: answer.status, headers: { 'Content-Type': 'application/json' } });
  }

  return { fetch: demoFetch, settings };
}
