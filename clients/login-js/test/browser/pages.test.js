import test from 'node:test';
import assert from 'node:assert/strict';
import { chromium } from 'playwright-core';
import { playground } from '../../site/server.js';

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

const shown = (screen) => page.waitForFunction((name) => document.querySelector('[data-screen].current:not(.entering)')?.dataset.screen === name, screen);

test('the QR code is drawn from the picture as the server sends it, after an XML declaration', async () => {
  await choose('enroll');
  assert.equal(await page.locator('[data-part=qr] svg:visible').count(), 1);
  assert.doesNotMatch(await page.locator('[data-part=qr]').innerHTML(), /<\?xml|DOCTYPE/);
});

test('a result shows one icon, and the other screens take no place on the page', async () => {
  for (const id of ['more-steps', 'mfa-locked', 'mfa-expired', 'link-verified', 'device-denied']) {
    await choose(id);
    await shown('result');
    assert.equal(await page.locator('[data-part=resultIcon] svg:visible').count(), 1, id);
    assert.equal(await page.evaluate(() => [...document.querySelectorAll('[data-screen] input')].filter((input) => input.getClientRects().length).length), 0, id);
  }
});

test('a device link that fails shows the entry form with its code, and the code can be sent again', async () => {
  for (const id of ['device-link-unknown', 'device-link-offline']) {
    await choose(id);
    await shown('deviceEntry');
    assert.equal(await page.inputValue('form[data-form=device] input[name=code]'), 'BCDF-GHJK', id);
    await page.click('form[data-form=device] button[type=submit]');
    await shown('deviceCheck');
  }
});

test('the document of Identity\'s own page has the chosen language and direction', async () => {
  await choose('sign-in');
  await page.click('#close');
  const root = () => page.evaluate(() => [document.documentElement.lang, document.documentElement.dir]);
  assert.deepEqual(await root(), ['en-US', 'ltr']);
  for (const [culture, direction] of [['ru-RU', 'ltr'], ['ar-IQ', 'rtl'], ['ku-IQ', 'rtl'], ['en-US', 'ltr']]) {
    await page.click('[data-part=languageButton]');
    await page.click(`[data-culture=${culture}]`);
    await page.waitForFunction((lang) => document.querySelector('.login-js-auth').lang === lang, culture);
    assert.deepEqual(await root(), [culture, direction]);
  }
});

test('a field is focused only when its screen is at rest', async () => {
  await choose('sign-in');
  await page.click('[data-go=access]');
  await shown('access');
  await page.click('[data-part=back]');
  assert.equal(await page.evaluate(() => document.activeElement.tagName), 'H1');
  await page.waitForFunction(() => document.activeElement.name === 'username');
  assert.equal(await page.locator('.entering, .leaving').count(), 0);
});

test('a password field shows only the pages\' own reveal button', async () => {
  await choose('sign-in');
  const hidden = await page.evaluate(() => !CSS.supports('selector(::-ms-reveal)') || [...document.styleSheets].some((sheet) =>
    [...sheet.cssRules].some((rule) => rule.selectorText?.includes('.password input::-ms-reveal') && rule.style.display === 'none')));
  assert.ok(hidden);
});

test('a notice follows the language and can be closed', async () => {
  await choose('sign-in-after-reset');
  const notice = page.locator('[data-screen=signIn] .notice.success');
  const before = await notice.locator('.notice-text').textContent();
  await page.click('[data-part=languageButton]');
  await page.click('[data-culture=ar-IQ]');
  await page.waitForFunction(() => document.querySelector('.login-js-auth').dir === 'rtl');
  assert.notEqual(await notice.locator('.notice-text').textContent(), before);
  await notice.locator('.notice-close').click();
  await notice.waitFor({ state: 'detached' });
});

test('while a request runs, the whole screen is disabled', async () => {
  const enabled = () => page.locator('[data-screen=signIn] :is(input, button):not([hidden]):enabled').count();
  await choose('sign-in-busy');
  assert.equal(await enabled(), 0);
  await choose('sign-in-providers');
  await page.click('[data-provider=microsoft]');
  await page.waitForFunction(() => document.getElementById('toast').textContent.includes('microsoft'));
  assert.equal(await enabled(), 0);
  assert.equal(await page.locator('.busy').count(), 1);
});

test('a code fills its cells, and a pasted one is sent at once', async () => {
  const clipboard = (text) => page.evaluate((value) => { navigator.clipboard.readText = async () => value; }, text);
  const cells = () => page.locator('[data-screen].current .cells').innerText().then((text) => text.replace(/\s/g, ''));
  await choose('mfa');
  await shown('mfa');
  await page.locator('form[data-form=mfa] input').pressSequentially('12a3');
  assert.equal(await cells(), '123');
  await clipboard('no code here 12');
  await page.click('form[data-form=mfa] [data-paste]');
  await page.waitForSelector('form[data-form=mfa] .field-error.shown');
  await clipboard('Your code is 654 321.');
  await page.click('form[data-form=mfa] [data-paste]');
  assert.equal(await cells(), '654321');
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

test('a host\'s own logo never shows Shift\'s first', async () => {
  const requests = [];
  const listen = (request) => requests.push(new URL(request.url()).pathname);
  let send;
  const held = new Promise((resolve) => { send = resolve; });
  await page.route('**/slow-logo.svg', async (route) => {
    await held;
    await route.fulfill({ contentType: 'image/svg+xml', body: "<svg xmlns='http://www.w3.org/2000/svg' width='90' height='90'/>" });
  });
  page.on('request', listen);
  const logo = () => page.evaluate(() => {
    const image = document.querySelector('[data-part=logo]');
    return { loaded: image.naturalWidth, height: image.getBoundingClientRect().height };
  });
  await page.goto(ORIGIN + '/pages?' + new URLSearchParams({ brand: 'own', logo: '/slow-logo.svg' }), { waitUntil: 'domcontentloaded' });
  await page.waitForSelector('[data-screen=signIn].current');
  assert.deepEqual(await logo(), { loaded: 0, height: 48 });
  send();
  await page.waitForFunction(() => document.querySelector('[data-part=logo]').naturalWidth === 90);
  assert.deepEqual(await logo(), { loaded: 90, height: 48 });
  assert.deepEqual(requests.filter((path) => path === '/images/shift.png'), []);
  page.off('request', listen);
  await page.unroute('**/slow-logo.svg');
  await ready();
});

test('the language button comes with its label, not before it', async () => {
  const own = await browser.newPage();
  let send;
  const held = new Promise((resolve) => { send = resolve; });
  // Identity's own page, as its README describes it.
  await own.route('**/Identity/login', (route) => route.fulfill({
    contentType: 'text/html',
    body: "<script type='module'>import { mountAuthPages } from '/dist/auth-pages/index.js'; mountAuthPages();</script>"
  }));
  await own.route('**/identity-auth.json', (route) => route.fulfill({ json: { languages: ['en-US', 'ar-IQ'] } }));
  await own.route('**/appsettings*.json', async (route) => {
    await held;
    await route.fulfill({ json: {} });
  });
  const button = () => own.evaluate(() => {
    const part = document.querySelector('[data-part=language]');
    return { hidden: part.hidden, label: part.querySelector('[data-part=languageLabel]').textContent.trim() };
  });
  await own.goto(ORIGIN + '/Identity/login', { waitUntil: 'domcontentloaded' });
  await own.waitForFunction(() => document.querySelector('[data-part=logo]')?.getAttribute('src'));
  assert.deepEqual(await button(), { hidden: true, label: '' });
  send();
  await own.waitForFunction(() => !document.querySelector('[data-part=language]').hidden);
  assert.deepEqual(await button(), { hidden: false, label: 'English' });
  await own.close();
});

test('in an app the tab icon changes while the pages show, and the app gets its own back', async () => {
  await page.goto(ORIGIN + '/playground');
  const seen = await page.evaluate(async () => {
    const icons = () => [...document.querySelectorAll('link[rel~="icon"]')].map((link) => link.getAttribute('href'));
    document.head.insertAdjacentHTML('beforeend', '<link rel="shortcut icon" href="data:,app">');
    const title = document.title;
    const language = () => [document.documentElement.lang, document.documentElement.dir].join();
    const appLanguage = language();
    const { mountAuthPages } = await import('/dist/auth-pages/index.js');
    const root = document.createElement('div');
    document.body.append(root);
    const unmount = await mountAuthPages({ root, client: window.auth, config: { title: 'Only a title', icon: 'data:,brand', languages: ['ar-IQ'] } });
    const during = icons();
    const brand = root.querySelector('[data-part=brandName]').textContent;
    const sameTitle = document.title === title;
    const sameLanguage = language() === appLanguage;
    const direction = root.querySelector('.login-js-auth').dir;
    unmount();
    return { during, after: icons(), brand, sameTitle, sameLanguage, direction };
  });
  assert.deepEqual(seen, { during: ['data:,brand'], after: ['/assets/mark.svg', 'data:,app'], brand: 'Only a title', sameTitle: true, sameLanguage: true, direction: 'rtl' });
});
