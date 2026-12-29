import { AuthenticationFailure, DeviceAuthorizationState, PasswordPolicyFailure } from '/dist/generated/identity.js';

const wire = await (await fetch('/test/fixtures/wire.json')).json();

// The recorded answers carry fixed dates, so they get one that is still ahead.
const later = new Date(Date.now() + 10 * 60_000).toISOString();
const fresh = (value) => Array.isArray(value) ? value.map(fresh)
  : value && typeof value === 'object' ? Object.fromEntries(Object.entries(value).map(([key, item]) => [key, key === 'expiresAt' ? later : fresh(item)]))
    : value;
const answer = (name, change) => {
  const { status, body } = fresh(wire.camelCase[name]);
  change?.(body);
  return { status, body };
};

const SAMPLE_QR = (() => {
  const size = 29;
  const corners = [[0, 0], [size - 7, 0], [0, size - 7]];
  const dark = (x, y) => {
    for (const [left, top] of corners) {
      const ring = Math.max(Math.abs(x - left - 3), Math.abs(y - top - 3));
      if (ring <= 4) return ring === 3 || ring <= 1;
    }
    return (x * 7 + y * 13 + x * y * 3) % 5 < 2;
  };
  let path = '';
  for (let y = 0; y < size; y++) for (let x = 0; x < size; x++) if (dark(x, y)) path += `M${x} ${y}h1v1h-1z`;
  return '<?xml version="1.0" encoding="UTF-8"?>\n<!DOCTYPE svg PUBLIC "-//W3C//DTD SVG 1.1//EN" "http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd">\n' +
    `<svg xmlns="http://www.w3.org/2000/svg" viewBox="-2 -2 ${size + 4} ${size + 4}" shape-rendering="crispEdges"><path fill="#fff" d="M-2-2h${size + 4}v${size + 4}h-${size + 4}z"/><path d="${path}"/></svg>`;
})();

const refuse = (code, passwordFailure) => answer('refused', (body) => {
  body.code = AuthenticationFailure[code];
  if (passwordFailure) body.passwordFailure = PasswordPolicyFailure[passwordFailure];
});
const step = (number, purpose) => answer('challengeMfa', (body) => Object.assign(body.challenge, { step: number, purpose }));
const device = (state, more) => answer('deviceAuthorization', (body) => Object.assign(body, { state: DeviceAuthorizationState[state] }, more));
const newAuthenticator = (purpose) => answer('challengeNewMfa', (body) => {
  body.challenge.newAuthenticator.svg = SAMPLE_QR;
  // As long as the server's own key: 32 letters.
  body.challenge.newAuthenticator.secret = 'JBSWY3DPEHPK3PXP'.repeat(2);
  body.challenge.purpose = purpose;
});
const opened = (purpose) => answer('securityLinkOpened', (body) => { body.purpose = purpose; });
const HANG = 'hang';
const OFFLINE = 'offline';

const session = answer('session');
const mfa = answer('challengeMfa');
const passwordChange = answer('challengePasswordChange');
const confirmPassword = step(5, 4);

// The tests put these in the queue of an address.
export { answer, device, mfa, newAuthenticator, passwordChange, refuse, session };

const defaults = {
  providers: [answer('providers')],
  login: [session],
  'login/mfa': [session],
  'mfa/recover': [newAuthenticator(6)],
  'mfa/password': [newAuthenticator(3)],
  'mfa/confirm': [answer('mfaChanged', (body) => { body.passwordAlsoChanged = false; })],
  'password-change/password': [passwordChange],
  'password-change/complete': [answer('passwordChanged')],
  'operations/cancel': [answer('cancelled')],
  'password-reset/request': [answer('deliveryRequested')],
  'password-reset/complete': [answer('returnToLogin')],
  'email-verification/request': [answer('deliveryRequested')],
  'email-verification/complete': [answer('emailVerificationCompleted')],
  'providers/microsoft/start': [answer('providerRedirect')],
  'providers/google/start': [answer('providerRedirect', (body) => { body.url = 'https://accounts.google.com/o/oauth2/v2/auth?client_id=demo'; })],
  refresh: [session],
  'app-code': [answer('appCode')],
  logout: [answer('devicesSignedOut')],
  'device/approve': [device('approved', { accountName: 'Jane Doe' })],
  'device/deny': [device('denied')],
  device: [device('pending')]
};

export function fakeIdentity(answers, real = globalThis.fetch.bind(globalThis)) {
  const queues = Object.fromEntries(Object.entries({ ...defaults, ...answers }).map(([route, list]) => [route, [...list]]));
  const calls = [];
  let delay = 0;
  const fetch = async (input, init) => {
    const { pathname } = new URL(typeof input === 'string' ? input : input.url, location.href);
    if (/^\/(appsettings|identity-auth)/.test(pathname)) return new Response('', { status: 404 });
    if (pathname === '/api/Auth/Refresh') return new Response('{}', { status: 400 });
    if (!pathname.startsWith('/api/identity/v2/')) return real(input, init);
    const path = pathname.slice('/api/identity/v2/'.length);
    calls.push({ path, body: init?.body ? JSON.parse(init.body) : null });
    const queue = queues[path] ?? queues[path.split('/')[0]];
    const found = queue.length > 1 ? queue.shift() : queue[0];
    if (found === HANG) return new Promise(() => {});
    const wait = found.delay ?? delay;
    if (wait) await new Promise((resolve) => setTimeout(resolve, wait));
    if (found === OFFLINE) throw new TypeError('Failed to fetch');
    return new Response(JSON.stringify(found.body), { status: found.status, headers: { 'Content-Type': 'application/json' } });
  };
  return { fetch, calls, answers: queues, slowDown: (ms) => { delay = ms; } };
}

const form = (name) => document.querySelector(`form[data-form="${name}"]`);
const shown = () => document.querySelector('[data-screen].current')?.dataset.screen;

async function until(condition) {
  const end = Date.now() + 5000;
  while (!condition()) {
    if (Date.now() > end) throw new Error('This state was not reached; the page shows "' + shown() + '".');
    await new Promise((resolve) => setTimeout(resolve, 10));
  }
}

const at = (name) => () => until(() => shown() === name);
const settled = (name) => () => until(() => !form(name).classList.contains('working'));
const send = (name, values) => () => {
  const target = form(name);
  for (const [field, value] of Object.entries(values)) target.elements[field].value = value;
  target.requestSubmit();
};
const press = (action) => () => document.querySelector(`[data-screen].current [data-action="${action}"]`).click();

const PASSWORD = 'a-long-sample-password';
const signIn = [at('signIn'), send('signIn', { username: 'jane', password: PASSWORD })];
const code = (name) => [at(name), send(name, { code: '123456' })];
const newPassword = (confirm = PASSWORD) => [at('newPassword'), send('newPassword', { password: PASSWORD, confirm })];
const recovery = [at('recovery'), send('recovery', { username: 'jane', password: PASSWORD, code: 'ABCD-EFGH-JKLM' })];
const email = [at('reset'), send('email', { identifier: 'jane' })];
const deviceAccount = [at('deviceCheck'), press('deviceContinue'), at('deviceAccount')];
const approve = [...deviceAccount, send('deviceAccount', { username: 'screen', password: PASSWORD })];

const LOGIN = { screen: 'Identity/login', ReturnUrl: 'orders' };
const CONSENT = { screen: 'Identity/Auth/AuthCode', AppId: 'demo-app', CodeChallenge: 'C0DE', ReturnUrl: 'orders' };
const DEVICE_ENTRY = { screen: 'Identity/device' };
const DEVICE = { ...DEVICE_ENTRY, code: 'BCDF-GHJK' };
const RESET_LINK = { screen: 'Identity/ResetPassword', hash: '#grant=demo&purpose=PasswordResetEmail' };
const VERIFY_LINK = { screen: 'Identity/VerifyEmail', hash: '#grant=demo&purpose=EmailVerify' };

// The id, the name, the screen it ends on, the address it opens, the fake answers, and what is done on the page.
const state = (id, name, screen, open, answers = {}, steps = [], more = {}) => ({ id, name, screen, open, answers, steps, ...more });

const refusedPasswords = [
  ['too-short', 'Too short', 'tooShort'],
  ['too-long', 'Too long', 'tooLong'],
  ['common', 'Too common', 'blocked'],
  ['characters', 'Characters not allowed', 'invalidText'],
  ['same', 'Same as the current one', 'sameAsCurrent']
].map(([id, name, failure]) => state('password-' + id, name, 'newPassword', LOGIN,
  { login: [passwordChange], 'password-change/complete': [refuse('invalidNewPassword', failure), answer('passwordChanged')] },
  [...signIn, ...newPassword(), settled('newPassword')]));

export const GROUPS = [
  ['Sign in', [
    state('sign-in', 'Sign in', 'signIn', LOGIN),
    state('sign-in-providers', 'With Microsoft and Google', 'signIn', LOGIN, {}, [], { offers: true }),
    state('sign-in-missing', 'Empty fields', 'signIn', LOGIN, {}, [at('signIn'), send('signIn', {})]),
    state('sign-in-busy', 'Signing in (loading)', 'signIn', LOGIN, { login: [HANG] }, signIn),
    state('sign-in-wrong', 'Wrong username or password', 'signIn', LOGIN, { login: [refuse('invalidProof'), session] }, [...signIn, settled('signIn')]),
    state('sign-in-locked', 'Too many tries', 'signIn', LOGIN, { login: [refuse('attemptsExhausted')] }, [...signIn, settled('signIn')]),
    state('sign-in-microsoft-only', 'Account uses Microsoft only', 'signIn', LOGIN, { login: [refuse('passwordSignInDisabled')] }, [...signIn, settled('signIn')], { offers: true }),
    state('sign-in-unavailable', 'Identity unavailable', 'signIn', LOGIN, { login: [answer('refusedUnavailable'), session] }, [...signIn, settled('signIn')]),
    state('sign-in-offline', 'No connection', 'signIn', LOGIN, { login: [OFFLINE, session] }, [...signIn, settled('signIn')]),
    state('sign-in-refused', 'Any other refusal', 'signIn', LOGIN, { login: [refuse('staleOperation'), session] }, [...signIn, settled('signIn')]),
    state('sign-in-after-reset', 'After a password reset', 'signIn', { ...LOGIN, securityLink: 'reset' }),
    state('sign-in-after-verification', 'After an email verification', 'signIn', { ...LOGIN, securityLink: 'verification' }),
    state('verify-step', 'Email not verified yet', 'verifyStep', LOGIN, { login: [step(4, 1)] }, signIn),
    state('more-steps', 'A step this page cannot take', 'result', LOGIN, { login: [step(6, 1)] }, signIn)
  ]],
  ['Microsoft and Google', [
    state('provider-return', 'Coming back (loading)', 'working', { ...LOGIN, hash: '#microsoft=demo' }, { 'providers/microsoft/complete': [HANG] }, [], { provider: 'microsoft', offers: true }),
    state('provider-no-account', 'No account for this email', 'signIn', { ...LOGIN, hash: '#google-error=providerAccountNotFound' }, {}, [], { offers: true }),
    state('provider-unverified', 'Email not confirmed', 'signIn', { ...LOGIN, hash: '#microsoft-error=providerEmailUnverified' }, {}, [], { offers: true }),
    state('provider-not-allowed', 'Wrong kind of account', 'signIn', { ...LOGIN, hash: '#microsoft-error=providerNotAllowedForAccount' }, {}, [], { offers: true }),
    state('provider-verify', 'Coming back, and the email is not verified', 'verifyStep', { ...LOGIN, hash: '#microsoft=demo' }, { 'providers/microsoft/complete': [step(4, 1)] }, [], { provider: 'microsoft', offers: true }),
    state('provider-failed', 'Cancelled or failed', 'signIn', { ...LOGIN, hash: '#microsoft-error=invalidGrant' }, {}, [], { offers: true })
  ]],
  ['Authenticator code (MFA)', [
    state('mfa', 'Enter the code', 'mfa', LOGIN, { login: [mfa] }, signIn),
    state('mfa-busy', 'Checking (loading)', 'mfa', LOGIN, { login: [mfa], 'login/mfa': [HANG] }, [...signIn, ...code('mfa')]),
    state('mfa-wrong', 'Wrong code', 'mfa', LOGIN, { login: [mfa], 'login/mfa': [refuse('invalidProof'), session] }, [...signIn, ...code('mfa'), settled('mfa')]),
    state('mfa-unavailable', 'Identity unavailable', 'mfa', LOGIN, { login: [mfa], 'login/mfa': [answer('refusedUnavailable'), session] }, [...signIn, ...code('mfa'), settled('mfa')]),
    state('mfa-locked', 'Too many tries', 'result', LOGIN, { login: [mfa], 'login/mfa': [refuse('attemptsExhausted')] }, [...signIn, ...code('mfa')]),
    state('mfa-expired', 'Took too long', 'result', LOGIN, { login: [mfa], 'login/mfa': [refuse('expired')] }, [...signIn, ...code('mfa')])
  ]],
  ['Password change', [
    state('password-confirm', 'Confirm the current password', 'password', LOGIN, { login: [confirmPassword] }, signIn),
    state('password-confirm-wrong', 'Current password is wrong', 'password', LOGIN, { login: [confirmPassword], 'password-change/password': [refuse('invalidProof'), passwordChange] },
      [...signIn, at('password'), send('password', { password: 'wrong' }), settled('password')]),
    state('password-change', 'You must change your password', 'newPassword', LOGIN, { login: [passwordChange] }, signIn),
    state('password-busy', 'Saving (loading)', 'newPassword', LOGIN, { login: [passwordChange], 'password-change/complete': [HANG] }, [...signIn, ...newPassword()]),
    state('password-missing', 'Empty new password', 'newPassword', LOGIN, { login: [passwordChange] }, [...signIn, at('newPassword'), send('newPassword', {})]),
    state('password-mismatch', 'Passwords do not match', 'newPassword', LOGIN, { login: [passwordChange] }, [...signIn, ...newPassword('another')]),
    ...refusedPasswords,
    state('password-then-mfa', 'Changed, and a code is needed', 'mfa', LOGIN, { login: [passwordChange], 'password-change/complete': [answer('passwordChanged', (body) => { body.continuation = mfa.body; })] }, [...signIn, ...newPassword()])
  ]],
  ['Authenticator app setup', [
    state('enroll', 'Scan the QR code', 'enroll', LOGIN, { login: [newAuthenticator(1)] }, signIn),
    state('enroll-wrong', 'Wrong code', 'enroll', LOGIN, { login: [newAuthenticator(1)], 'mfa/confirm': [refuse('invalidProof'), answer('mfaChanged')] }, [...signIn, ...code('enroll'), settled('enroll')]),
    state('enroll-busy', 'Confirming (loading)', 'enroll', LOGIN, { login: [newAuthenticator(1)], 'mfa/confirm': [HANG] }, [...signIn, ...code('enroll')])
  ]],
  ['Help with an account', [
    state('access', "Can't access your account?", 'access', { ...LOGIN, view: 'access' }),
    state('forgot', 'Forgot password', 'reset', { ...LOGIN, view: 'reset' }),
    state('forgot-busy', 'Sending the email (loading)', 'reset', { ...LOGIN, view: 'reset' }, { 'password-reset/request': [HANG] }, email),
    state('forgot-unavailable', 'Email could not be requested', 'reset', { ...LOGIN, view: 'reset' }, { 'password-reset/request': [answer('refusedUnavailable'), answer('deliveryRequested')] }, [...email, settled('email')]),
    state('forgot-sent', 'Check your inbox', 'sent', { ...LOGIN, view: 'reset' }, {}, email),
    state('verification', 'Ask for a verification email', 'reset', { ...LOGIN, view: 'verification' }),
    state('verification-sent', 'Verification email sent', 'sent', { ...LOGIN, view: 'verification' }, {}, email),
    state('recovery-required', 'Authenticator was reset', 'recovery', LOGIN, { login: [step(2, 1)] }, signIn),
    state('recovery', 'Recover the authenticator app', 'recovery', { ...LOGIN, view: 'recovery' }),
    state('recovery-wrong', 'Wrong recovery code', 'recovery', { ...LOGIN, view: 'recovery' }, { 'mfa/recover': [refuse('invalidProof'), newAuthenticator(6)] }, [...recovery, settled('recovery')]),
    state('recovery-enroll', 'Set up the new app', 'enroll', { ...LOGIN, view: 'recovery' }, {}, recovery),
    state('recovery-done', 'Recovery completed', 'signIn', { ...LOGIN, view: 'recovery' }, { 'mfa/confirm': [answer('returnToLogin')] }, [...recovery, ...code('enroll')])
  ]],
  ['Links from emails', [
    state('link-checking', 'Opening the link (loading)', 'working', RESET_LINK, { 'security-link/open': [HANG] }),
    state('link-reset', 'Choose a new password', 'newPassword', RESET_LINK, { 'security-link/open': [opened(7)] }),
    state('link-reset-done', 'Password was reset', 'signIn', RESET_LINK, { 'security-link/open': [opened(7)] }, newPassword()),
    state('link-verify', 'Verify your email', 'linkVerify', VERIFY_LINK, { 'security-link/open': [opened(9)] }),
    state('link-verified', 'Email verified', 'result', VERIFY_LINK, { 'security-link/open': [opened(9)], 'email-verification/complete': [answer('emailVerificationCompleted', (body) => { body.redirectUrl = null; })] }, [at('linkVerify'), press('verifyEmail')]),
    state('link-verified-address', 'Email verified, and the host names a page', 'result', VERIFY_LINK,
      { 'security-link/open': [opened(9)] }, [at('linkVerify'), press('verifyEmail')]),
    state('link-expired', 'Expired, used or replaced', 'result', RESET_LINK, { 'security-link/open': [refuse('expired')] }),
    state('link-reset-refused', 'New password not confirmed', 'result', RESET_LINK, { 'security-link/open': [opened(7)], 'password-reset/complete': [refuse('expired')] }, newPassword()),
    state('link-unavailable', 'Identity unavailable', 'result', RESET_LINK, { 'security-link/open': [OFFLINE, opened(7)] })
  ]],
  ['App access', [
    state('consent-loading', 'Getting the code (loading)', 'working', CONSENT, { 'app-code': [HANG] }, [], { session: true }),
    state('consent', 'Allow the app', 'consent', CONSENT, {}, [], { session: true }),
    state('consent-expired', 'Session expired', 'signIn', CONSENT, { refresh: [refuse('invalidGrant')] }, [], { session: true }),
    state('consent-refused', 'App not found or not allowed', 'result', CONSENT, { 'app-code': [refuse('staleOperation')] }, [], { session: true }),
    state('consent-unavailable', 'Identity unavailable', 'result', CONSENT, { 'app-code': [OFFLINE] }, [], { session: true }),
    state('consent-incomplete', 'Address without an app', 'result', { screen: 'Identity/Auth/AuthCode' })
  ]],
  ['Device sign-in', [
    state('device', 'Enter the code', 'deviceEntry', DEVICE_ENTRY),
    state('device-incomplete', 'Link with a code that is not complete', 'deviceEntry', { ...DEVICE_ENTRY, code: 'BCDF-G' }),
    state('device-checking', 'Checking the code (loading)', 'working', DEVICE, { device: [HANG] }),
    state('device-unknown', 'Code not found', 'deviceEntry', DEVICE_ENTRY, { device: [refuse('invalidGrant'), device('pending')] }, [at('deviceEntry'), send('device', { code: 'BCDF-GHJK' }), settled('device')]),
    state('device-link-unknown', 'Link with a code that is not found', 'deviceEntry', DEVICE, { device: [refuse('invalidGrant'), device('pending')] }),
    state('device-link-offline', 'Link, no connection', 'deviceEntry', DEVICE, { device: [OFFLINE, device('pending')] }),
    state('device-link-locked', 'Link, too many attempts', 'deviceEntry', DEVICE, { device: [refuse('attemptsExhausted')] }),
    state('device-check', 'Is this your device?', 'deviceCheck', DEVICE),
    state('device-account', 'Which account?', 'deviceAccount', DEVICE, {}, deviceAccount),
    state('device-account-wrong', 'Wrong username or password', 'deviceAccount', DEVICE, { 'device/approve': [refuse('invalidProof'), device('approved', { accountName: 'Jane Doe' })] }, [...approve, settled('deviceAccount')]),
    state('device-not-allowed', 'Account may not sign in devices', 'deviceAccount', DEVICE, { 'device/approve': [refuse('deviceSignInNotAllowed')] }, [...approve, settled('deviceAccount')]),
    state('device-step', 'Account has a step to finish', 'deviceAccount', DEVICE, { 'device/approve': [passwordChange] }, [...approve, settled('deviceAccount')]),
    state('device-done', 'Device signed in', 'result', DEVICE, {}, approve),
    state('device-denied', 'Device refused', 'result', DEVICE, {}, [at('deviceCheck'), press('deviceDeny')]),
    state('device-expired', 'Code expired', 'result', DEVICE, { device: [device('expired')] }),
    state('device-decided', 'Somebody else decided first', 'result', DEVICE, { device: [device('pending'), device('denied')], 'device/approve': [refuse('staleOperation')] }, approve),
    state('device-used', 'Code already used', 'result', DEVICE, { device: [device('consumed')] })
  ]]
];

export const STATES = GROUPS.flatMap(([group, states]) => states.map((item) => ({ ...item, group })));
export const storedSession = JSON.stringify(wire.PascalCase.session.body.Session);

export async function play(item) {
  for (const action of item.steps) await action();
  await until(() => shown() === item.screen);
}
