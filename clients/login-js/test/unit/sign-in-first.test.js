import test from 'node:test';
import assert from 'node:assert/strict';
import { registerHooks } from 'node:module';
import { readFileSync } from 'node:fs';
import { memoryStorage } from './helpers.js';

const blazor = new URL('../../../../ShiftIdentity.Blazor/wwwroot/', import.meta.url);
const dashboard = new URL('../../../../ShiftIdentity.Dashboard.Blazor/wwwroot/', import.meta.url);

// In an app, Login JS lies next to the script.
registerHooks({
  resolve: (specifier, context, next) => next(specifier === './login-js/dist/index.js'
    ? new URL('../../src/index.ts', import.meta.url).href
    : specifier, context)
});

const { signInFirst, pages } = await import(new URL('ShiftSoftware.ShiftIdentity.Blazor.lib.module.js', blazor).href);

const APP = {
  CookieDomain: 'example.com',
  ShiftIdentity: { AppName: 'orders', BaseUrl: 'https://identity-api.example.com/api/', FrontEndBaseUrl: 'https://identity.example.com/', SignInFirst: true }
};
const LOCAL = { ShiftIdentity: APP.ShiftIdentity };
const IDENTITY = { CookieDomain: 'example.com', FrontEndBaseUrl: 'https://app.example.com', ShiftIdentity: { SignInFirst: true } };

const JSON_TYPE = new Headers({ 'content-type': 'application/json' });
const PAGE = { ok: true, status: 200, headers: new Headers({ 'content-type': 'text/html; charset=utf-8' }), json: () => Promise.reject(new SyntaxError('no JSON')) };

const refusing = () => { throw new DOMException('The browser refuses.', 'SecurityError'); };

function open(address, { settings = APP, cookie = '', token, base = 'https://app.example.com/', saved = memoryStorage(), environment = 'Production', ofEnvironment = null, respond } = {}) {
  const left = [];
  const url = new URL(address, base);
  const requests = [];
  if (token) saved.setItem('token', token);
  Object.assign(globalThis, {
    document: { baseURI: base, cookie, addEventListener() {}, removeEventListener() {} },
    location: { href: url.href, origin: url.origin, pathname: url.pathname, search: url.search, hash: url.hash, replace: (to) => left.push(to) },
    localStorage: saved,
    Blazor: { _internal: { getApplicationEnvironment: () => environment } },
    fetch: async (to, init) => {
      requests.push([String(to), init?.cache]);
      if (respond) return respond(String(to));
      const file = String(to).endsWith(`/appsettings.${environment}.json`) ? ofEnvironment : settings;
      return { ok: file !== null, status: file === null ? 404 : 200, headers: JSON_TYPE, json: async () => file };
    }
  });
  return { left, requests, saved };
}

async function run(address, options) {
  const page = open(address, options);
  page.sent = await signInFirst();
  assert.equal(page.left.length, page.sent ? 1 : 0);
  return page;
}

test('without a session the sign-in page opens, with the address to come back to', async () => {
  const page = await run('/orders/7?tab=lines#notes');
  assert.equal(page.sent, true);
  const url = new URL(page.left[0]);
  assert.equal(url.origin + url.pathname, 'https://identity.example.com/Identity/Auth/AuthCode');
  assert.equal(url.searchParams.get('AppId'), 'orders');
  assert.equal(url.searchParams.get('ReturnUrl'), 'orders/7?tab=lines#notes');
  assert.match(url.searchParams.get('CodeChallenge'), /^[0-9A-F]{128}$/i);
  assert.equal(url.searchParams.get('SignOut'), null);
  // What the app needs to finish the sign-in, where its own Login JS looks for it.
  assert.ok(page.saved.getItem('loginjs.session.redirect'));
  assert.deepEqual(page.requests, [['https://app.example.com/appsettings.Production.json', 'no-cache'], ['https://app.example.com/appsettings.json', 'no-cache']]);
});

test('after a sign-out the page is asked to end its own session, as the app asks it', async () => {
  const page = await run('/', { cookie: 'identity-sign-out=true' });
  assert.equal(new URL(page.left[0]).searchParams.get('SignOut'), 'true');
});

test('a session in the shared cookie starts the app, without one request', async () => {
  for (const cookie of ['refresh-token=abc', 'theme=dark; refresh-token=abc', 'theme=dark;refresh-token=abc']) {
    const page = await run('/', { cookie });
    assert.equal(page.sent, false);
    assert.deepEqual(page.requests, []);
  }
  for (const cookie of ['', 'refresh-token=', 'refresh-token=; theme=dark', 'old-refresh-token=abc']) {
    assert.equal((await run('/', { cookie })).sent, true, cookie);
  }
});

test('a saved token starts the app, without one request, also in an app with a shared cookie', async () => {
  for (const settings of [APP, LOCAL, IDENTITY]) {
    const page = await run('/', { settings, token: '{}' });
    assert.equal(page.sent, false);
    assert.deepEqual(page.requests, []);
  }
  assert.equal((await run('/', { settings: LOCAL })).sent, true);
});

test('the file of the environment wins, value by value, as in the app', async () => {
  const staging = { ShiftIdentity: { frontEndBaseUrl: 'https://identity-staging.example.com' } };
  const page = await run('/', { environment: 'Staging', ofEnvironment: staging });
  assert.equal(new URL(page.left[0]).origin, 'https://identity-staging.example.com');
  assert.equal(new URL(page.left[0]).searchParams.get('AppId'), 'orders');
  assert.equal((await run('/', { settings: {}, ofEnvironment: APP })).sent, true);
  assert.equal((await run('/', { ofEnvironment: { ShiftIdentity: { SignInFirst: false } } })).sent, false);
});

test('an app that does not know its environment starts as before', async () => {
  assert.equal((await run('/', { environment: '' })).sent, false);
});

test('Identity itself opens its own page, and keeps its session in local storage', async () => {
  assert.deepEqual((await run('/', { settings: IDENTITY })).left, ['https://app.example.com/Identity/login']);
  assert.deepEqual((await run('/Identity/UserList?page=2', { settings: IDENTITY })).left,
    ['https://app.example.com/Identity/login?ReturnUrl=Identity%2FUserList%3Fpage%3D2']);
  assert.equal((await run('/', { settings: { ...IDENTITY, FrontEndBaseUrl: 'https://other.example.com' } })).sent, false);
});

test('an app that hosts Identity opens its own page, as the app does', async () => {
  const settings = { ShiftIdentity: { ...APP.ShiftIdentity, FrontEndBaseUrl: 'https://app.example.com/' } };
  assert.deepEqual((await run('/orders', { settings })).left, ['https://app.example.com/Identity/login?ReturnUrl=orders']);
});

test('an app on the host of Identity, under another path, opens the page of Identity', async () => {
  const at = (FrontEndBaseUrl) => ({ ShiftIdentity: { ...APP.ShiftIdentity, FrontEndBaseUrl } });
  const portal = await run('https://app.example.com/portal/orders', { base: 'https://app.example.com/portal/', settings: at('https://app.example.com') });
  assert.equal(new URL(portal.left[0]).pathname, '/Identity/Auth/AuthCode');
  const root = await run('/orders', { settings: at('https://app.example.com/id') });
  assert.equal(new URL(root.left[0]).pathname, '/id/Identity/Auth/AuthCode');
  const identity = await run('https://app.example.com/id/', { base: 'https://app.example.com/id/', settings: { ...IDENTITY, FrontEndBaseUrl: 'https://app.example.com/id' } });
  assert.deepEqual(identity.left, ['https://app.example.com/id/Identity/login']);
});

test('the pages that work without a session are left alone', async () => {
  const addresses = ['/Auth/Token?AuthCode=x', '/auth/token/', ...pages.map((page) => '/Identity/' + page), '/identity/RESETPASSWORD/7', '/Identity/login/'];
  for (const settings of [APP, IDENTITY]) {
    for (const address of addresses) {
      const page = await run(address, { settings });
      assert.equal(page.sent, false, address);
      assert.deepEqual(page.requests, []);
    }
    assert.equal((await run('/Identity/loginHistory', { settings })).sent, true);
    assert.equal((await run('/auth/tokens', { settings })).sent, true);
  }
});

test('the list of these pages is the one of the start script of Identity', () => {
  const script = readFileSync(new URL('ShiftSoftware.ShiftIdentity.Dashboard.Blazor.lib.module.js', dashboard), 'utf8');
  assert.deepEqual(eval(/const pages = (\[.*?\]);/.exec(script)[1]), pages);
});

test('without the setting, or with a value missing, the app starts as before', async () => {
  const without = (name) => ({ ...APP, ShiftIdentity: { ...APP.ShiftIdentity, [name]: undefined } });
  for (const settings of [null, {}, [], 'text', without('SignInFirst'), without('AppName'), without('BaseUrl'), without('FrontEndBaseUrl'),
    { ...APP, ShiftIdentity: { ...APP.ShiftIdentity, SignInFirst: 'true' } }, { ...APP, ShiftIdentity: { ...APP.ShiftIdentity, SignInFirst: false } }]) {
    assert.equal((await run('/', { settings })).sent, false, JSON.stringify(settings));
  }
});

test('the names of the settings are read as .NET reads them, in upper or lower case', async () => {
  const { AppName, BaseUrl, FrontEndBaseUrl } = APP.ShiftIdentity;
  const page = await run('/', { settings: { cookiedomain: 'example.com', shiftidentity: { appName: AppName, BaseURL: BaseUrl, frontendbaseurl: FrontEndBaseUrl, signInFirst: true } } });
  assert.equal(page.sent, true);
});

test('when the file of the environment cannot be read, the values of another environment are not used', async () => {
  let calls = 0;
  const respond = () => calls++ === 0 ? { ok: false, status: 503 } : { ok: true, status: 200, headers: JSON_TYPE, json: async () => APP };
  assert.equal((await run('/', { respond })).sent, false);
});

test('a host that sends its start page for a missing file has no such file', async () => {
  const missing = (name, settings) => (to) => to.endsWith(name) ? PAGE : { ok: true, status: 200, headers: JSON_TYPE, json: async () => settings };
  assert.equal((await run('/', { respond: missing('/appsettings.Production.json', APP) })).sent, true);
  assert.deepEqual((await run('/', { respond: missing('/appsettings.Production.json', IDENTITY) })).left, ['https://app.example.com/Identity/login']);
  assert.equal((await run('/', { respond: missing('/appsettings.json', APP) })).sent, true);
  const typed = (type, body) => (to) => to.endsWith('/appsettings.json') ? { ok: true, status: 200, headers: JSON_TYPE, json: async () => APP } : { ok: true, status: 200, headers: new Headers(type), json: body };
  assert.equal((await run('/', { respond: typed({ 'content-type': 'Text/HTML' }, PAGE.json) })).sent, true);
  // Settings with another type, or with none, are read: they can hold other values.
  for (const type of [{}, { 'content-type': 'text/plain' }]) {
    assert.equal((await run('/', { respond: typed(type, async () => ({ ShiftIdentity: { SignInFirst: false } })) })).sent, false);
  }
  // Every address answers with a page: there are no settings.
  assert.equal((await run('/', { respond: () => PAGE })).sent, false);
});

test('when something fails, the app starts', async () => {
  const failures = {
    offline: { respond: () => Promise.reject(new TypeError('Failed to fetch')) },
    'a settings file that the server cannot send now': { respond: () => ({ ok: false, status: 503 }) },
    'settings that are no JSON': { respond: () => ({ ok: true, status: 200, headers: JSON_TYPE, json: () => Promise.reject(new SyntaxError('no JSON')) }) },
    'local storage that is refused': { saved: { getItem: refusing, setItem: refusing, removeItem: refusing } },
    'a full local storage': { saved: { getItem: () => null, removeItem: () => {}, setItem: refusing } },
    'an address that is no address': { settings: { ...IDENTITY, FrontEndBaseUrl: 'identity' } }
  };
  for (const [name, options] of Object.entries(failures)) {
    assert.equal((await run('/', options)).sent, false, name);
  }
  assert.equal((await run('https://app.example.com//other.example.com/x')).sent, false);
});

test('an app under a path comes back under that path', async () => {
  const base = 'https://app.example.com/portal/';
  const page = await run('https://app.example.com/portal/orders', { base });
  assert.equal(new URL(page.left[0]).searchParams.get('ReturnUrl'), 'orders');
  assert.deepEqual(page.requests.map(([to]) => to), [base + 'appsettings.Production.json', base + 'appsettings.json']);
  assert.equal((await run('https://app.example.com/portal', { base })).sent, false);
});
