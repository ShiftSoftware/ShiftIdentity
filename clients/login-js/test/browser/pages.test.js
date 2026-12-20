import test from 'node:test';
import assert from 'node:assert/strict';
import { chromium } from 'playwright-core';
import { playground } from '../../playground/server.js';

const ORIGIN = 'http://localhost:5301';
const server = playground();

let browser;
let page;
let problems = [];
test.before(async () => {
  await new Promise((resolve) => server.listen(5301, resolve));
  browser = await chromium.launch({ channel: process.env.LOGINJS_BROWSER ?? 'msedge' });
  page = await browser.newPage({ viewport: { width: 1280, height: 900 } });
  page.on('pageerror', (error) => problems.push(error.message));
  page.on('console', (message) => { if (message.type() === 'error') problems.push(message.text()); });
});
test.after(async () => {
  await browser?.close();
  server.close();
});

async function ready() {
  await page.waitForFunction(() => document.documentElement.dataset.playground);
  assert.equal(await page.evaluate(() => document.documentElement.dataset.playground), 'ready', await page.locator('#toast').textContent());
  assert.deepEqual(problems.splice(0), []);
}

async function choose(id) {
  if (await page.locator('#panel').isHidden()) await page.click('#open');
  await Promise.all([page.waitForEvent('load'), page.click(`#states [data-state="${id}"]`)]);
  await ready();
}

const FAILS_IN_PLACE = /wrong|locked|unavailable|offline|refused|only|provider-(no|un|failed)|unknown|not-allowed|device-step|too-|common|characters|same/;

test('the playground shows every state with no Identity server', async (t) => {
  await page.goto(ORIGIN + '/pages');
  await ready();
  const states = await page.evaluate(async () => (await import('/playground/states.js')).STATES.map(({ id, screen }) => ({ id, screen })));
  assert.ok(states.length > 60, states.length + ' states');
  assert.equal(new Set(states.map((item) => item.id)).size, states.length);
  for (const { id, screen } of states) {
    await t.test(id, async () => {
      await choose(id);
      assert.equal(await page.locator('[data-screen].current').getAttribute('data-screen'), screen);
      if (FAILS_IN_PLACE.test(id) && screen !== 'result') await page.waitForSelector('[data-screen].current .notice:not(.info):not(.success)', { timeout: 3000 });
      if (/busy/.test(id)) await page.waitForSelector('[data-screen].current form.working', { timeout: 3000 });
    });
  }
});

test('the rest of a flow works by hand from a state', async () => {
  await choose('mfa-wrong');
  await page.fill('form[data-form="mfa"] input[name=code]', '654321');
  await page.waitForFunction(() => document.getElementById('toast').textContent.includes('/orders'), null, { timeout: 5000 });
});

test('language, direction and branding change from the panel', async () => {
  await choose('sign-in');
  const change = async (name, value) => {
    await Promise.all([page.waitForEvent('load'), page.selectOption(`#look [name=${name}]`, value)]);
    await ready();
  };
  const direction = () => page.evaluate(() => document.querySelector('html[dir], .login-js-auth[dir]').dir);
  await change('lang', 'ar-IQ');
  assert.equal(await direction(), 'rtl');
  assert.notEqual(await page.locator('[data-screen=signIn] h1').textContent(), 'Login');
  await change('dir', 'ltr');
  assert.equal(await direction(), 'ltr');
  await change('lang', 'en-US');
  await change('brand', 'sample');
  assert.equal(await page.locator('[data-part=brandName]').textContent(), 'Northwind');
  assert.equal(await page.locator('[data-part=logo]').getAttribute('alt'), 'Northwind');
  assert.equal(await page.title(), 'Sign in to Northwind');
  assert.equal(await page.locator('link[rel=icon]').count(), 1);
  assert.match(await page.locator('link[rel=icon]').getAttribute('href'), /^data:image\/svg/);
});

test('by default the pages carry Shift\'s brand and offer no providers', async () => {
  await page.goto(ORIGIN + '/pages');
  await ready();
  const look = () => page.evaluate(async () => {
    const logo = document.querySelector('[data-part=logo]');
    await logo.decode();
    const host = document.querySelector('.login-js-auth');
    const button = getComputedStyle(host.querySelector('form[data-form=signIn] button.primary'));
    return {
      logo: logo.src.split('/').at(-1).slice(0, 14),
      name: host.querySelector('[data-part=brandName]').textContent,
      button: [button.backgroundColor, button.color],
      providers: [...host.querySelectorAll('[data-provider]:not([hidden])')].map((item) => item.dataset.provider)
    };
  });
  await page.waitForLoadState('networkidle');
  assert.deepEqual(await look(), { logo: 'shift.png', name: 'Shift Software', button: ['rgb(248, 203, 78)', 'rgb(33, 33, 33)'], providers: [] });

  if (await page.locator('#panel').isHidden()) await page.click('#open');
  await Promise.all([page.waitForEvent('load'), page.check('#look [name=google]')]);
  await ready();
  await page.waitForSelector('[data-provider=google]:not([hidden])');
  assert.deepEqual((await look()).providers, ['google']);

  const logo = "data:image/svg+xml,<svg xmlns='http://www.w3.org/2000/svg' width='9' height='9'/>";
  await page.goto(ORIGIN + '/pages?' + new URLSearchParams({ brand: 'own', logo, primaryColor: '#c62828' }));
  await ready();
  const own = await look();
  assert.notEqual(own.logo, 'shift.png');
  assert.deepEqual([own.name, own.button], ['', ['rgb(198, 40, 40)', 'rgb(255, 255, 255)']]);
});

test('in an app the tab icon changes while the pages show, and the app gets its own back', async () => {
  await page.goto(ORIGIN + '/');
  const seen = await page.evaluate(async () => {
    const icons = () => [...document.querySelectorAll('link[rel~="icon"]')].map((link) => link.getAttribute('href'));
    document.head.insertAdjacentHTML('beforeend', '<link rel="shortcut icon" href="data:,app">');
    const title = document.title;
    const { mountAuthPages } = await import('/dist/auth-pages/index.js');
    const root = document.createElement('div');
    document.body.append(root);
    const unmount = await mountAuthPages({ root, client: window.auth, config: { title: 'Only a title', icon: 'data:,brand' } });
    const during = icons();
    const brand = root.querySelector('[data-part=brandName]').textContent;
    const sameTitle = document.title === title;
    unmount();
    return { during, after: icons(), brand, sameTitle };
  });
  assert.deepEqual(seen, { during: ['data:,brand'], after: ['data:,app'], brand: 'Only a title', sameTitle: true });
});
