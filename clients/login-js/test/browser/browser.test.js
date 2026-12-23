import test from 'node:test';
import assert from 'node:assert/strict';
import { chromium } from 'playwright-core';
import { playground } from '../../site/server.js';

import { IDENTITY_URL, PASSWORD, PLAIN as USERNAME } from '../identity/helpers.js';
const IDENTITY = encodeURIComponent('http://localhost:5300');
const PLAYGROUND = 'http://localhost:5300/playground?identity=' + IDENTITY;
const server = playground(IDENTITY_URL);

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

test('two tabs renew at the same moment and both stay signed in', async () => {
  const context = await browser.newContext();
  const first = await context.newPage();
  await headlessSignIn(first);
  const second = await context.newPage();
  await second.goto(PLAYGROUND);
  let refreshes = 0;
  context.on('request', (request) => { if (request.url().endsWith('/v2/refresh')) refreshes += 1; });
  await first.evaluate(() => {
    const key = 'loginjs-playground.session';
    localStorage.setItem(key, JSON.stringify({ ...JSON.parse(localStorage.getItem(key)), accessExpiresAt: Date.now() - 1000 }));
  });
  const tokens = await Promise.all([first, second].map((page) => page.evaluate(() => window.auth.getToken())));
  assert.equal(tokens[0].kind, 'tokenAvailable');
  assert.equal(tokens[0].token, tokens[1].token);
  assert.equal(refreshes, 1);
  await context.close();
});

test('a token near its end is renewed without a call from the app', async () => {
  const context = await browser.newContext();
  const page = await context.newPage();
  await headlessSignIn(page);
  await page.evaluate(() => {
    const key = 'loginjs-playground.session';
    localStorage.setItem(key, JSON.stringify({ ...JSON.parse(localStorage.getItem(key)), accessExpiresAt: Date.now() + 30000 }));
  });
  const renewed = page.waitForResponse((response) => response.url().endsWith('/v2/refresh'));
  await page.reload();
  assert.equal((await renewed).status(), 200);
  await context.close();
});

test('sign-in through Identity\'s page comes back signed in', async () => {
  const context = await browser.newContext();
  // The DevHost's test-client app returns to https://client.invalid/callback; the playground stands in for that app.
  await context.route('https://client.invalid/**', (route) =>
    route.fulfill({ status: 302, headers: { location: 'http://localhost:5300/Auth/Token' + new URL(route.request().url()).search + '&identity=' + IDENTITY } }));
  const page = await context.newPage();
  await page.goto(PLAYGROUND);
  await page.click('#page');
  await page.waitForURL(/\/Identity\/Auth\/AuthCode\?AppId=/, { timeout: 30000 });
  await page.waitForSelector('[data-screen=signIn].current', { timeout: 30000 });
  await page.fill('[data-screen=signIn] input[name=username]', USERNAME);
  await page.fill('[data-screen=signIn] input[name=password]', PASSWORD);
  await page.click('[data-screen=signIn] button[type=submit]');

  const allow = page.getByRole('button', { name: /allow/i });
  const back = page.waitForURL(/localhost:5300\/signed-in/, { timeout: 30000 });
  await Promise.race([back, allow.click({ timeout: 30000 }).catch(() => {})]);
  await back;

  await page.waitForFunction(() => document.getElementById('user').textContent !== 'null');
  assert.equal((await result(page)).kind, 'signedIn');
  assert.equal((await user(page)).username, USERNAME);
  const stored = await page.evaluate(() => JSON.parse(localStorage.getItem('loginjs-playground.session')));
  assert.ok(stored.accessToken);
  assert.equal(await page.evaluate(() => localStorage.getItem('loginjs-playground.session.redirect')), null);
  await context.close();
});

test('auth pages mounted in an app sign in, hand back the return address and unmount', async () => {
  const page = await browser.newPage();
  await page.goto('http://localhost:5300/auth-pages?identity=' + IDENTITY);
  const form = page.locator('#auth form[data-form="signIn"]');
  await form.locator('input[name=username]').fill(USERNAME);
  await form.locator('input[name=password]').fill(PASSWORD);
  await form.locator('button[type=submit]').click();

  await page.waitForSelector('#signed-in:not([hidden])', { timeout: 30000 });
  assert.equal(await page.locator('#return-url').textContent(), '/orders');
  assert.equal(await page.locator('.login-js-auth').count(), 0);
  assert.equal(await page.title(), 'Login JS auth pages in an app');
  assert.equal(new URL(page.url()).pathname, '/auth-pages');
  const stored = await page.evaluate(() => JSON.parse(localStorage.getItem('loginjs-playground.session')));
  assert.ok(stored.accessToken);
  await page.close();
});

test('auth pages mounted in an app catch the return from Identity\'s page', async () => {
  const context = await browser.newContext();
  await context.route('https://client.invalid/**', (route) =>
    route.fulfill({ status: 302, headers: { location: 'http://localhost:5300/auth-pages' + new URL(route.request().url()).search + '&identity=' + IDENTITY } }));
  const page = await context.newPage();
  await page.goto(PLAYGROUND);
  await page.click('#page');
  await page.waitForURL(/\/Identity\/Auth\/AuthCode\?AppId=/, { timeout: 30000 });
  await page.waitForSelector('[data-screen=signIn].current', { timeout: 30000 });
  await page.fill('[data-screen=signIn] input[name=username]', USERNAME);
  await page.fill('[data-screen=signIn] input[name=password]', PASSWORD);
  await page.click('[data-screen=signIn] button[type=submit]');

  const allow = page.getByRole('button', { name: /allow/i });
  const back = page.waitForURL(/localhost:5300\/auth-pages/, { timeout: 30000 });
  await Promise.race([back, allow.click({ timeout: 30000 }).catch(() => {})]);
  await back;

  await page.waitForSelector('#signed-in:not([hidden])', { timeout: 30000 });
  assert.equal(await page.locator('#return-url').textContent(), '/signed-in');
  const stored = await page.evaluate(() => JSON.parse(localStorage.getItem('loginjs-playground.session')));
  assert.ok(stored.accessToken);
  await context.close();
});

// An app that signs in through Identity's page, at the DevHost's test-client address.
async function appContext() {
  const context = await browser.newContext();
  await context.route('https://client.invalid/**', (route) =>
    route.fulfill({ status: 302, headers: { location: 'http://localhost:5300/Auth/Token' + new URL(route.request().url()).search + '&identity=' + IDENTITY } }));
  return context;
}

async function openIdentity(page) {
  await page.goto(PLAYGROUND);
  await page.click('#page');
  await page.waitForURL(/\/Identity\/Auth\/AuthCode\?AppId=/, { timeout: 30000 });
  await page.waitForSelector('[data-screen=signIn].current, [data-screen=consent].current', { timeout: 30000 });
  return page.locator('[data-screen].current').getAttribute('data-screen');
}

async function fillSignIn(page) {
  await page.fill('[data-screen=signIn] input[name=username]', USERNAME);
  await page.fill('[data-screen=signIn] input[name=password]', PASSWORD);
  await page.click('[data-screen=signIn] button[type=submit]');
  await page.waitForSelector('[data-screen=consent].current', { timeout: 30000 });
}

async function allow(page) {
  await page.click('[data-action=allow]');
  await page.waitForURL(/localhost:5300\/signed-in/, { timeout: 30000 });
  await page.waitForFunction(() => document.getElementById('user').textContent !== 'null');
}

test('after the app signs out, Identity asks for the password again', async () => {
  const context = await appContext();
  const page = await context.newPage();
  assert.equal(await openIdentity(page), 'signIn');
  await fillSignIn(page);
  await allow(page);
  assert.equal(await openIdentity(page), 'consent', 'without a sign-out Identity still knows the user');
  await allow(page);

  await page.goto(PLAYGROUND);
  await page.click('#sign-out');
  await page.waitForFunction(() => document.getElementById('user').textContent === 'null');
  assert.equal(await openIdentity(page), 'signIn');
  assert.doesNotMatch(page.url(), /SignOut/i);
  assert.equal(await page.evaluate(() => localStorage.getItem('token')), null);

  await page.goBack();
  await page.goForward();
  await page.waitForSelector('[data-screen=signIn].current', { timeout: 30000 });

  await fillSignIn(page);
  await page.reload();
  await page.waitForSelector('[data-screen=consent].current', { timeout: 30000 });
  await allow(page);
  assert.equal(await openIdentity(page), 'consent', 'the next sign-in does not sign out again');
  await context.close();
});

test('an Allow page left open in another tab does not bring back the user who signed out', async () => {
  const context = await appContext();
  const page = await context.newPage();
  await openIdentity(page);
  await fillSignIn(page);
  await allow(page);

  const other = await context.newPage();
  assert.equal(await openIdentity(other), 'consent');
  await page.goto(PLAYGROUND);
  await page.click('#sign-out');
  await page.waitForFunction(() => document.getElementById('user').textContent === 'null');
  assert.equal(await openIdentity(page), 'signIn');

  await other.click('[data-action=allow]');
  await other.waitForSelector('[data-screen=signIn].current', { timeout: 30000 });
  assert.match(other.url(), /\/Identity\/Auth\/AuthCode/);
  await context.close();
});
