import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash, randomUUID } from 'node:crypto';
import { chromium } from 'playwright-core';
import { playground } from '../../site/server.js';
import { APP_CALLBACK, APP_ID, IDENTITY_URL, PASSWORD, PLAIN, api } from '../identity/helpers.js';

// The app and Identity share the playground's origin: the app is its first page, and it passes Identity's paths on.
const ORIGIN = 'http://localhost:5302';
const server = playground(IDENTITY_URL);
// A host page that serves the auth pages on Identity's own addresses.
const LOGIN_JS_PAGE = `<!DOCTYPE html><html lang="en"><head><meta charset="utf-8"><title>Identity</title></head><body><script type="module">
  import { mountAuthPages } from '/dist/auth-pages/index.js';
  mountAuthPages({ config: { organization: 'Identity', api: location.origin } });
</script></body></html>`;

let browser;
test.before(async () => {
  await new Promise((resolve) => server.listen(5302, resolve));
  browser = await chromium.launch({ channel: process.env.LOGINJS_BROWSER ?? 'msedge' });
});
test.after(async () => {
  await browser?.close();
  server.close();
});

const identities = {
  'the Blazor pages': async () => {},
  'the Login JS pages': (context) => context.route(/\/Identity\/(login|Auth\/AuthCode)/i, (route) => route.fulfill({ contentType: 'text/html', body: LOGIN_JS_PAGE }))
};

async function signInAndAllow(page) {
  await page.locator('input[autocomplete=username], input[type=text]').first().fill(PLAIN);
  await page.locator('input[type=password]').first().fill(PASSWORD);
  await page.locator('button[type=submit]').first().click();
  await page.getByRole('button', { name: /^allow$/i }).click({ timeout: 30000 });
}

const apps = {
  async 'Login JS'(context) {
    await context.route('https://client.invalid/**', (route) => route.fulfill({
      status: 302, headers: { location: ORIGIN + '/Auth/Token' + new URL(route.request().url()).search + '&identity=' + encodeURIComponent(ORIGIN) }
    }));
    const page = await context.newPage();
    await page.goto(ORIGIN + '/playground?identity=' + encodeURIComponent(ORIGIN));
    await page.click('#page');
    await signInAndAllow(page);
    await page.waitForURL(/\/signed-in/, { timeout: 30000 });
    await page.waitForFunction(() => document.getElementById('user').textContent !== 'null');
    const user = JSON.parse(await page.locator('#user').textContent());
    assert.equal(user.username, PLAIN);
    assert.equal(await page.evaluate(async () => (await window.auth.getToken({ renew: true })).kind), 'tokenAvailable');
  },
  // The requests of ShiftIdentityService in ShiftIdentity.Blazor, on the addresses deployed apps use.
  async 'a Blazor app'(context) {
    await context.route('https://client.invalid/**', (route) => route.fulfill({ contentType: 'text/html', body: '<title>App</title>' }));
    const page = await context.newPage();
    const verifier = randomUUID();
    const challenge = createHash('sha512').update(verifier).digest('hex').toUpperCase();
    await page.goto(`${ORIGIN}/Identity/Auth/AuthCode?AppId=${APP_ID}&CodeChallenge=${challenge}&ReturnUrl=orders`);
    await signInAndAllow(page);
    await page.waitForURL('https://client.invalid/**', { timeout: 30000 });
    const callback = new URL(page.url());
    assert.equal(callback.origin + callback.pathname, APP_CALLBACK);
    assert.equal(callback.searchParams.get('ReturnUrl'), 'orders');
    const exchanged = await api('/api/Auth/TokenWithAppIdOnly', { AppId: APP_ID, AuthCode: callback.searchParams.get('AuthCode'), CodeVerifier: verifier });
    assert.equal(exchanged.status, 200, JSON.stringify(exchanged.body));
    assert.equal(exchanged.body.entity.userData.username, PLAIN);
    const renewed = await api('/api/Auth/Refresh', { RefreshToken: exchanged.body.entity.refreshToken });
    assert.equal(renewed.status, 200);
  }
};

for (const [identity, prepare] of Object.entries(identities)) {
  for (const [app, run] of Object.entries(apps)) {
    test(`${app} signs in through ${identity} of Identity`, async () => {
      const context = await browser.newContext();
      await prepare(context);
      await run(context);
      await context.close();
    });
  }
}
