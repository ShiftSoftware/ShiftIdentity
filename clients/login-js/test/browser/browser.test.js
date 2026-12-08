import test from 'node:test';
import assert from 'node:assert/strict';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright-core';
import { playground } from '../../playground/server.js';

import { IDENTITY_URL, PASSWORD, PLAIN as USERNAME } from '../identity/helpers.js';
const IDENTITY = encodeURIComponent('http://localhost:5300');
const PLAYGROUND = 'http://localhost:5300/?identity=' + IDENTITY;
const server = playground(IDENTITY_URL);
const DIST = fileURLToPath(new URL('../../dist/', import.meta.url));

let browser;
test.before(async () => {
  await new Promise((resolve) => server.listen(5300, resolve));
  browser = await chromium.launch({ channel: process.env.LOGINJS_BROWSER ?? 'msedge' });
});
test.after(async () => {
  await browser?.close();
  server.close();
});

const user = async (page) => JSON.parse(await page.locator('#user').textContent());
const result = async (page) => JSON.parse(await page.locator('#result').textContent());

async function headlessSignIn(page) {
  await page.goto(PLAYGROUND);
  await page.fill('#username', USERNAME);
  await page.fill('#password', PASSWORD);
  await page.click('#sign-in button');
  await page.waitForFunction(() => document.getElementById('user').textContent !== 'null');
}

test('headless sign-in, then a token', async () => {
  const page = await browser.newPage();
  await headlessSignIn(page);
  assert.equal((await result(page)).kind, 'signedIn');
  assert.equal((await user(page)).username, USERNAME);

  await page.click('#token');
  await page.waitForFunction(() => document.getElementById('result').textContent.includes('tokenAvailable'));
  assert.ok((await result(page)).token.split('.').length === 3);
  await page.close();
});

test('a wrong password shows the refusal', async () => {
  const page = await browser.newPage();
  await page.goto(PLAYGROUND);
  await page.fill('#password', 'wrong-password');
  await page.click('#sign-in button');
  await page.waitForFunction(() => document.getElementById('result').textContent.includes('refused'));
  assert.deepEqual(await result(page), { kind: 'refused', reason: 'invalidProof' });
  await page.close();
});

test('signing out in one tab signs out the other', async () => {
  const context = await browser.newContext();
  const first = await context.newPage();
  await headlessSignIn(first);
  const second = await context.newPage();
  await second.goto(PLAYGROUND);
  assert.equal((await user(second)).username, USERNAME);

  await first.click('#sign-out');
  await second.waitForFunction(() => document.getElementById('user').textContent === 'null', null, { timeout: 5000 });
  await context.close();
});

test('sign-in through Identity\'s page comes back signed in', async () => {
  // The auth page loads Login JS from jsDelivr, which the DevHost's CSP refuses: run this build in its place.
  const context = await browser.newContext({ bypassCSP: true });
  await context.route('https://cdn.jsdelivr.net/npm/@shift-software/login-js@latest/dist/**', (route) =>
    route.fulfill({ path: DIST + new URL(route.request().url()).pathname.split('/dist/')[1] }));
  // The DevHost's test-client app returns to https://client.invalid/callback; the playground stands in for that app.
  await context.route('https://client.invalid/**', (route) =>
    route.fulfill({ status: 302, headers: { location: 'http://localhost:5300/Auth/Token' + new URL(route.request().url()).search + '&identity=' + IDENTITY } }));
  const page = await context.newPage();
  await page.goto(PLAYGROUND);
  await page.click('#page');
  await page.locator('input[name=username]:visible').fill(USERNAME, { timeout: 30000 });
  await page.locator('input[name=password]:visible').fill(PASSWORD);
  await page.locator('button[type=submit]:visible').click();

  const allow = page.getByRole('button', { name: /allow/i });
  const back = page.waitForURL(/localhost:5300\/signed-in/, { timeout: 30000 });
  await Promise.race([back, allow.click({ timeout: 30000 }).catch(() => {})]);
  await back;

  await page.waitForFunction(() => document.getElementById('user').textContent !== 'null');
  assert.equal((await result(page)).kind, 'signedIn');
  assert.equal((await user(page)).username, USERNAME);
  const stored = await page.evaluate(() => JSON.parse(localStorage.getItem('loginjs-playground.session')));
  assert.equal(stored.source, 'app');
  assert.equal(await page.evaluate(() => localStorage.getItem('loginjs-playground.session.redirect')), null);
  await context.close();
});
