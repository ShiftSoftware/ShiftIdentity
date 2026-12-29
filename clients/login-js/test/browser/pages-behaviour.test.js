import test from 'node:test';
import assert from 'node:assert/strict';
import { chromium } from 'playwright-core';
import { playground } from '../../site/server.js';

// What a person can do on the pages: get out of every screen, try again after an error, and read everything on any window.
const ORIGIN = 'http://localhost:5303';
const server = playground();

let browser;
let page;
let states;
test.before(async () => {
  await new Promise((resolve) => server.listen(5303, resolve));
  browser = await chromium.launch({ channel: process.env.LOGINJS_BROWSER ?? 'msedge' });
  page = await browser.newPage({ viewport: { width: 1280, height: 900 }, reducedMotion: 'reduce' });
  await page.goto(ORIGIN + '/pages');
  states = await page.evaluate(async () => (await import('/playground/states.js')).STATES.map(({ id, open }) => ({ id, open })));
});
test.after(async () => {
  await browser?.close();
  server.close();
});

async function openState(id, look = {}, target = page) {
  const { hash = '', ...open } = states.find((item) => item.id === id).open;
  await target.goto('about:blank');
  await target.goto(ORIGIN + '/pages?' + new URLSearchParams({ state: id, ...open, ...look }) + hash);
  await target.waitForFunction(() => document.documentElement.dataset.playground === 'ready', null, { timeout: 8000 });
}

const shown = (screen) => page.waitForFunction((name) => document.querySelector('[data-screen].current:not(.entering)')?.dataset.screen === name, screen, { timeout: 4000 });
const arrow = () => page.locator('[data-part=back].shown').count();
const calls = (path) => page.evaluate((name) => globalThis.identityCalls.filter((call) => call.path === name).map((call) => call.body), path);
// Other answers for an address. The text is run in the page, where "make" has the builders of the playground.
const answers = (path, list) => page.evaluate(async ([name, text]) => {
  globalThis.identityAnswers[name] = new Function('make', 'return ' + text)(await import('/playground/states.js'));
}, [path, list]);
const press = (form) => page.click(`form[data-form="${form}"] [type=submit]`);
const sendCode = (code) => page.locator('form[data-form=mfa] [name=code]').pressSequentially(code);
const secrets = () => page.evaluate(() => [...document.querySelectorAll('input[type=password], [data-code=digits]')].map((input) => input.value).join('')
  + (document.querySelector('[data-part=setupKey]').dataset.key ?? '') + document.querySelector('[data-part=setupKey]').textContent + document.querySelector('[data-part=qr]').innerHTML);
const fill = (form, values) => page.evaluate(([name, entries]) => {
  for (const [field, value] of Object.entries(entries)) document.querySelector(`form[data-form="${name}"]`).elements[field].value = value;
}, [form, values]);
const title = () => page.locator('[data-screen].current .open .notice-title').first().textContent();
const left = (text) => page.waitForFunction((part) => document.getElementById('toast').textContent.includes(part), text, { timeout: 4000 });

test('the error of a refused sign-in has the link to the account help, and only one such link shows', async () => {
  for (const id of ['sign-in-wrong', 'sign-in-locked', 'sign-in-microsoft-only', 'provider-no-account']) {
    await openState(id);
    await page.waitForSelector('[data-screen].current .open [data-part=noticeHelp]', { timeout: 2000 });
    assert.equal(await page.locator('[data-part=help].open').count(), 0, id);
  }
  await page.click('[data-part=noticeHelp]');
  await shown('access');
  await page.click('[data-part=back]');
  await shown('signIn');
  assert.equal(await page.locator('.notice:visible').count(), 0);
  assert.equal(await page.locator('[data-part=help].open').count(), 1);
});

test('every new press closes the old error first, also when a field is wrong', async () => {
  await openState('sign-in-wrong');
  await fill('signIn', { username: '', password: 'x' });
  await page.click('form[data-form=signIn] [type=submit]');
  await page.waitForFunction(() => !document.querySelector('.notice'));

  await openState('sign-in-wrong');
  await fill('signIn', { username: 'jane', password: 'x' });
  const absent = await page.evaluate(async () => {
    const before = globalThis.identityCalls.length;
    const pressed = performance.now();
    document.querySelector('form[data-form=signIn]').requestSubmit();
    while (globalThis.identityCalls.length === before) await new Promise((resolve) => setTimeout(resolve, 5));
    return performance.now() - pressed;
  });
  assert.ok(absent >= 240, 'the error was away for ' + absent + ' ms');
});

test('every step has a way back that ends the step and empties the secrets', async () => {
  for (const id of ['mfa', 'password-confirm', 'password-change', 'enroll', 'verify-step']) {
    await openState(id);
    assert.equal(await arrow(), 1, id);
    await page.click('[data-part=back]');
    await shown('signIn');
    assert.equal((await calls('operations/cancel')).length, 1, id);
    assert.equal(await arrow(), 0, id);
    assert.deepEqual(await page.evaluate(() => [...document.querySelectorAll('.password input, .otp input')].map((input) => input.value).join('')), '', id);
    assert.equal(await page.inputValue('form[data-form=signIn] [name=username]'), 'jane', id);
  }
  await openState('enroll');
  await page.click('[data-action=cancelSetup]');
  await shown('signIn');
  assert.equal((await calls('operations/cancel')).length, 1);
});

test('an answer that comes after the person went back does not open a step', async () => {
  await openState('mfa');
  await page.evaluate(() => {
    const form = document.querySelector('form[data-form=mfa]');
    form.code.value = '123456';
    form.requestSubmit();
  });
  await page.goBack();
  await shown('signIn');
  assert.equal(await arrow(), 0);
});

test('a late answer to an older sign-in changes nothing in the newer one', async () => {
  for (const late of ["make.refuse('attemptsExhausted')", 'make.session', 'make.passwordChange']) {
    await openState('mfa');
    await answers('login', '[{ ...make.mfa, delay: 10 }]');
    await answers('login/mfa', `[{ ...${late}, delay: 900 }, { ...make.refuse('invalidProof'), delay: 10 }]`);
    await sendCode('111111');
    await page.goBack();
    await shown('signIn');
    await fill('signIn', { username: 'bob', password: 'another-password' });
    await press('signIn');
    await shown('mfa');
    assert.equal(await page.isEnabled('form[data-form=mfa] [name=code]'), true, 'the field waits for the old answer');
    assert.equal(await page.isEnabled('[data-part=back]'), true, 'the arrow waits for the old answer');
    await page.waitForTimeout(1100);
    await shown('mfa');
    assert.equal(await page.isEnabled('[data-part=back]'), true);
    assert.equal(await page.evaluate(() => localStorage.getItem('token')), null, 'the first person is signed in');
    // The step of the second person is still open: its code is refused as a code, not as an ended session.
    await sendCode('222222');
    await page.waitForSelector('[data-screen=mfa].current .open .notice-title');
    assert.equal(await title(), 'That password or code was not accepted. Try again.', late);
    // The page ended the step of the first person, and the one that the late answer opened. The second person's is open.
    assert.equal((await calls('operations/cancel')).length, late === 'make.passwordChange' ? 2 : 1, late);
  }
});

test('the recovery that opens from a password change ends that change', async () => {
  await openState('password-change');
  await fill('newPassword', { password: 'a-new-sample-password', confirm: 'a-new-sample-password' });
  await page.click('[data-part=recoverLink]');
  await shown('recovery');
  assert.equal(await secrets(), '');
  await page.click('[data-part=back]');
  await shown('signIn');
  assert.equal((await calls('operations/cancel')).length, 1);
});

test('no password, code or setup key stays on the page after its step', async () => {
  await openState('enroll');
  assert.notEqual(await secrets(), '');
  await page.click('[data-part=back]');
  await shown('signIn');
  assert.equal(await secrets(), '');

  await openState('recovery-done');
  assert.equal(await secrets(), '');

  await openState('device-done');
  assert.equal(await secrets(), '');
});

test('two quick presses on the arrow go back once', async () => {
  await openState('sign-in');
  await page.click('[data-part=help] [data-go=access]');
  await shown('access');
  await page.evaluate(() => { for (let press = 0; press < 2; press++) document.querySelector('[data-part=back]').click(); });
  await shown('signIn');
  await page.click('[data-part=help] [data-go=access]');
  await shown('access');
  await page.click('[data-part=back]');
  await shown('signIn');
});

test('Back, Forward and reload of the browser follow the screens', async () => {
  await openState('sign-in');
  await page.fill('form[data-form=signIn] [name=username]', 'jane');
  await page.click('[data-part=help] [data-go=access]');
  await shown('access');
  await page.click('[data-go=recovery]');
  await shown('recovery');
  assert.equal(await page.inputValue('form[data-form=recovery] [name=username]'), 'jane');
  await page.goBack();
  await shown('access');
  await page.click('[data-go=reset]');
  await shown('reset');
  await page.goBack();
  await shown('access');
  await page.goForward();
  await shown('reset');
  await page.reload();
  await shown('reset');
  await page.click('[data-part=back]');
  await shown('access');
  await page.goBack();
  await shown('signIn');
  assert.equal(await arrow(), 0);

  await openState('mfa');
  await page.goBack();
  await shown('signIn');
  await page.goForward();
  await shown('signIn');
});

test('a refused code leaves an empty field, and a code that did not arrive can be sent again', async () => {
  await openState('mfa-wrong');
  assert.equal(await title(), 'That password or code was not accepted. Try again.');
  assert.equal(await page.inputValue('form[data-form=mfa] [name=code]'), '');
  assert.equal(await page.evaluate(() => document.activeElement.name), 'code');

  await openState('mfa-unavailable');
  assert.equal(await page.inputValue('form[data-form=mfa] [name=code]'), '123456');
  await page.focus('form[data-form=mfa] [name=code]');
  await page.keyboard.press('End');
  await page.keyboard.type('6');
  assert.equal(await page.inputValue('form[data-form=mfa] [name=code]'), '6');
});

test('the button pressed after the page has sent the code by itself does not hide the refusal', async () => {
  await openState('enroll-wrong');
  await page.keyboard.press('Enter');
  assert.equal(await title(), 'That password or code was not accepted. Try again.');
  await page.waitForTimeout(1100);
  await page.focus('form[data-form=enroll] [name=code]');
  await page.keyboard.press('Enter');
  await page.waitForSelector('[data-screen].current .field-error.shown');
});

test('a password that the server refuses is not called empty', async () => {
  await openState('password-too-short');
  assert.equal(await page.locator('[data-screen].current .field-error.shown').count(), 0);
  assert.equal(await page.getAttribute('form[data-form=newPassword] [name=password]', 'aria-invalid'), 'true');
});

test('a person without the authenticator gets out of the forced password change', async () => {
  await openState('password-change');
  assert.equal(await page.locator('[data-part=savePassword]').textContent(), 'Change Password');
  await page.click('[data-part=recoverLink]');
  await shown('recovery');
  assert.equal(await page.inputValue('form[data-form=recovery] [name=username]'), 'jane');

  await openState('recovery-required');
  assert.equal(await page.inputValue('form[data-form=recovery] [name=username]'), 'jane');
  assert.equal(await page.locator('[data-screen].current .notice.info').isVisible(), true);
});

test('the pages of an email link lead to the login page', async () => {
  for (const id of ['link-reset', 'link-verify', 'link-expired', 'link-unavailable']) {
    await openState(id);
    assert.equal(await page.locator('[data-part=exit]').isVisible(), true, id);
    assert.equal(await arrow(), 0, id);
    await page.click('[data-part=exit]');
    await left('Identity%2Flogin');
  }
  assert.equal(await page.locator('[data-part=recoverLink]').isVisible(), false);

  await openState('link-expired');
  await page.click('[data-action=result]');
  await shown('reset');
  assert.equal(await arrow(), 1);
  await page.click('[data-part=back]');
  await left('Identity%2Flogin');
});

test('a link that did not arrive can be tried again, and a lost answer says what to do', async () => {
  await openState('link-unavailable');
  await page.click('[data-action=result]');
  await shown('newPassword');
  assert.equal((await calls('security-link/open')).every((body) => body.grant === 'demo'), true);
  assert.equal(await page.locator('[data-part=resetNote]').isVisible(), true);

  await openState('link-reset-refused');
  assert.match(await page.locator('[data-part=resultText]').textContent(), /try signing in with the new password first/);
});

test('after a verification the browser goes to the page that the host named', async () => {
  await openState('link-verified-address');
  await left('app.example.test');
  assert.equal(await page.locator('[data-part=resultAction]').textContent(), 'Continue');
  await openState('link-verified');
  assert.equal(await page.locator('[data-part=resultAction]').textContent(), 'Go to login');
  assert.equal(await page.locator('#toast').isVisible(), false);
});

test('an email is asked for in the language that the page shows', async () => {
  await openState('forgot', { lang: 'ar-IQ' });
  await page.fill('form[data-form=email] [name=identifier]', 'jane');
  await page.click('form[data-form=email] [type=submit]');
  await shown('sent');
  assert.equal((await calls('password-reset/request'))[0].language, 'ar-IQ');
  assert.equal(await arrow(), 1);
});

test('a button says what it does while it works, and a screen reader hears it', async () => {
  await openState('sign-in-busy');
  assert.equal(await page.locator('form[data-form=signIn] [type=submit]').innerText(), 'Signing in…');
  assert.equal(await page.getAttribute('form[data-form=signIn]', 'aria-busy'), 'true');
  await openState('forgot-busy');
  assert.equal(await page.locator('form[data-form=email] [type=submit]').innerText(), 'Sending request…');
  await openState('sign-in');
  assert.equal(await page.locator('[data-screen].current').getByLabel('Password', { exact: true }).count(), 1);
  assert.equal(await page.locator('[data-screen].current').getByRole('button', { name: 'Show Password' }).count(), 1);
});

test('a device code: incomplete, typed, and decided by somebody else', async () => {
  await openState('device-incomplete');
  assert.equal(await page.inputValue('form[data-form=device] [name=code]'), 'BCDF-G');
  assert.equal(await title(), 'That code is not complete. Enter the 8 letters shown on the device.');

  await openState('device');
  await page.fill('form[data-form=device] [name=code]', 'bcdf ghjk');
  await page.click('form[data-form=device] [type=submit]');
  await shown('deviceCheck');
  assert.equal(new URL(page.url()).searchParams.get('code'), 'BCDF-GHJK');
  await page.click('[data-action=deviceContinue]');
  await shown('deviceAccount');
  await page.click('[data-part=back]');
  await shown('deviceCheck');
  await page.goBack();
  await shown('deviceEntry');

  await openState('device-decided');
  await shown('result');

  // Refused, and the device still waits: the person hears it, and can try again.
  await openState('device-account');
  await answers('device/approve', "[make.refuse('staleOperation')]");
  await fill('deviceAccount', { username: 'jane', password: 'x' });
  await press('deviceAccount');
  await page.waitForSelector('[data-screen=deviceAccount].current .open .notice-title');
  assert.equal(await title(), 'The request could not be completed. Please try again.');

  // A reload stays on the screen, with its arrow. Going back while a code is read shows the form for the code.
  await openState('device');
  await page.fill('form[data-form=device] [name=code]', 'bcdf ghjk');
  await press('device');
  await shown('deviceCheck');
  await page.click('[data-action=deviceContinue]');
  await shown('deviceAccount');
  await page.reload();
  await shown('deviceAccount');
  assert.equal(await arrow(), 1);
  // An expired code is read again on the way back. Going back once more, while it is read, shows the form for the code.
  await answers('device/approve', "[make.refuse('expired')]");
  await answers('device', "[{ ...make.device('pending'), delay: 900 }]");
  await fill('deviceAccount', { username: 'jane', password: 'x' });
  await press('deviceAccount');
  await shown('result');
  await page.goBack();
  await shown('working');
  await page.goBack();
  await shown('deviceEntry');
  await page.waitForTimeout(1100);
  await shown('deviceEntry');
});

test('an Arabic keyboard can type the code', async () => {
  await openState('mfa');
  await page.click('form[data-form=mfa] [name=code]');
  await page.keyboard.type('٦٥٤٣٢١', { delay: 20 });
  await left('/orders');
  assert.equal((await calls('login/mfa'))[0].code, '654321');
});

test('the verification email goes to the account that signs in, also when nobody typed its name', async () => {
  await openState('provider-verify');
  await page.click('[data-action=sendVerification]');
  await shown('reset');
  assert.equal((await calls('email-verification/request')).length, 0);
  assert.equal(await arrow(), 1);
});

test('a newer link from an email opens in the same tab, in its own language', async () => {
  await openState('link-expired', { lang: 'ar' });
  assert.equal(await page.evaluate(() => JSON.parse(localStorage.getItem('ShiftSettings')).Language.CultureName), 'ar-IQ');
  assert.equal(await page.evaluate(() => document.documentElement.dir), 'rtl');
  await page.evaluate(() => { location.hash = '#grant=newer&purpose=PasswordResetEmail'; });
  await page.waitForFunction(() => globalThis.identityCalls.filter((call) => call.path === 'security-link/open').length === 2);
  assert.equal((await calls('security-link/open'))[1].grant, 'newer');
  assert.equal(new URL(page.url()).hash, '');
});

test('a sign-in for an app keeps its help screen on a reload, and the question to allow the app on Back and Forward', async () => {
  const CONSENT = { screen: 'Identity/Auth/AuthCode', AppId: 'demo-app', CodeChallenge: 'demo', ReturnUrl: 'orders' };
  await openState('sign-in', CONSENT);
  await page.click('[data-part=help] [data-go=access]');
  await shown('access');
  await page.reload();
  await shown('access');
  await page.click('[data-part=back]');
  await shown('signIn');

  await openState('mfa', CONSENT);
  await sendCode('123456');
  await shown('consent');
  assert.equal(await secrets(), '');
  await page.goForward();
  await page.waitForTimeout(200);
  await shown('consent');

  // Signed out in another tab: "Allow" asks for the sign-in, also when the browser's history is at a help screen.
  await openState('sign-in', CONSENT);
  await page.click('[data-part=help] [data-go=access]');
  await shown('access');
  await page.goBack();
  await shown('signIn');
  await fill('signIn', { username: 'jane', password: 'x' });
  await press('signIn');
  await shown('consent');
  await page.goForward();
  await page.evaluate(() => localStorage.removeItem('token'));
  await page.click('[data-action=allow]');
  await shown('signIn');
});

// An app's own page, with the pages in a box that is narrower than the window.
async function openApp() {
  await page.route(ORIGIN + '/app', (route) => route.fulfill({ contentType: 'text/html', body: '<!doctype html><meta charset="utf-8"><body><div id="box" style="width:480px"></div>' }));
  await page.goto(ORIGIN + '/app');
  await page.evaluate(async () => {
    const [{ mountAuthPages }, { AUTH_PAGES_MARKUP }, { create }, make] = await Promise.all(['/dist/auth-pages/index.js', '/dist/auth-pages/markup.js', '/dist/index.js', '/playground/states.js'].map((path) => import(path)));
    const real = globalThis.fetch.bind(globalThis);
    globalThis.MARKUP = AUTH_PAGES_MARKUP;
    globalThis.box = document.getElementById('box');
    globalThis.mount = async (answers) => {
      localStorage.clear();
      globalThis.fetch = make.fakeIdentity(answers ?? { login: [make.refuse('invalidProof'), make.newAuthenticator(1), make.passwordChange] }, real).fetch;
      return mountAuthPages({ root: box, client: create({ identityUrl: location.origin }), onSignedIn(target) { globalThis.signedInTo = target; }, config: { languages: ['en-US', 'ar-IQ'] } });
    };
    globalThis.until = async (what, condition) => {
      for (const end = Date.now() + 3000; !condition();) {
        if (Date.now() > end) throw new Error(what);
        await new Promise((resolve) => setTimeout(resolve, 5));
      }
    };
  });
}

test('the card fits the box that an app gives it', async () => {
  await openApp();
  await page.evaluate(async () => { globalThis.unmount = await mount(); });
  const { card, box } = await page.evaluate(() => ({ card: document.querySelector('.card').getBoundingClientRect().width, box: document.getElementById('box').scrollWidth }));
  assert.ok(card <= 480 && box === 480, `${card} pixels, and the box scrolls ${box}`);
});

test('a finished sign-in in an app leaves no secret in the page', async () => {
  await openApp();
  const left = await page.evaluate(async () => {
    const make = await import('/playground/states.js');
    const secrets = () => [...box.querySelectorAll('input[type=password], [data-code=digits]')].map((input) => input.value).join('')
      + (box.querySelector('[data-part=setupKey]').dataset.key ?? '') + box.querySelector('[data-part=qr]').innerHTML;
    box.innerHTML = MARKUP;
    const unmount = await mount({ login: [make.newAuthenticator(1)], 'mfa/confirm': [make.answer('mfaChanged', (body) => { body.continuation = make.session.body; })] });
    const current = () => box.querySelector('[data-screen].current')?.dataset.screen;
    const send = (name, values) => {
      const form = box.querySelector(`form[data-form=${name}]`);
      for (const [field, value] of Object.entries(values)) form.elements[field].value = value;
      form.requestSubmit();
    };
    send('signIn', { username: 'jane', password: 'a-sample-password' });
    await until('no set-up', () => current() === 'enroll');
    const during = secrets().length;
    send('enroll', { code: '123456' });
    await until('not signed in', () => globalThis.signedInTo !== undefined);
    const after = secrets();
    box.querySelector('form[data-form=signIn]').elements.password.value = 'typed-again';
    unmount();
    return { during: during > 0, after, unmounted: secrets() };
  });
  assert.deepEqual(left, { during: true, after: '', unmounted: '' });
});

test('a markup of its own can leave out any part but the card and the viewport, and use other classes', async () => {
  await openApp();
  const problems = await page.evaluate(async () => {
    const found = [];
    let now = '';
    addEventListener('error', (event) => found.push(now + ': ' + event.message));
    addEventListener('unhandledrejection', (event) => found.push(now + ': ' + event.reason));
    const parts = [...new Set([...MARKUP.matchAll(/data-part="(\w+)"/g)].map((match) => match[1]))].filter((name) => !['card', 'viewport'].includes(name));
    const changes = [
      ['no language menu', (html) => html.replace(/<div class="language"[\s\S]*?<\/ul>\s*<\/div>/, '')],
      ['no notice', (html) => html.replace(/<template[\s\S]*<\/template>/, '')],
      ['other classes', (html) => html.replace(/class="(field|password|otp|reveal|notice|card|viewport|cells)[^"]*"/g, 'class="own"')],
      ...parts.map((name) => ['no ' + name, (html) => html.replaceAll(`data-part="${name}"`, '')])
    ];
    const current = () => box.querySelector('[data-screen].current')?.dataset.screen;
    const field = (name) => box.querySelector('form[data-form=signIn]').elements[name];
    for (const [name, change] of changes) {
      now = name;
      box.innerHTML = change(MARKUP);
      const unmount = await mount();
      try {
        const signIn = async (next) => {
          field('username').value = 'jane';
          field('password').value = 'a-sample-password';
          box.querySelector('form[data-form=signIn]').requestSubmit();
          await until(name + ': the page does not go on to ' + next, () => current() === next && !box.querySelector('.working'));
        };
        await signIn('signIn');
        await signIn('enroll');
        box.querySelector('[data-action=cancelSetup]').click();
        await until(name + ': no way back', () => current() === 'signIn');
        if (field('password').value) found.push(name + ': the password stays');
        await signIn('newPassword');
        box.querySelector('[data-screen=newPassword] [data-go=recovery]').click();
        await until(name + ': no recovery', () => current() === 'recovery');
      } catch (error) {
        found.push(String(error));
      }
      unmount();
    }
    return found;
  });
  assert.deepEqual(problems, []);
});

test('Back from the app does not bring back a page that still says "Signing in…"', async () => {
  // Playwright turns off the browser's memory of whole pages. Every real browser has it.
  const real = await chromium.launch({ channel: process.env.LOGINJS_BROWSER ?? 'msedge', ignoreDefaultArgs: ['--disable-back-forward-cache'] });
  try {
    const own = await real.newPage();
    await own.addInitScript(() => addEventListener('pageshow', (event) => { if (event.persisted) sessionStorage.setItem('kept', 'yes'); }));
    await openState('mfa', {}, own);
    await own.fill('form[data-form=mfa] [name=code]', '654321');
    await own.waitForFunction(() => document.querySelector('[data-screen=working].current'));
    await own.goto(ORIGIN + '/docs/');
    await own.goBack();
    await own.waitForFunction(() => document.querySelector('[data-screen].current')?.dataset.screen === 'mfa', null, { timeout: 8000 });
    assert.equal(await own.evaluate(() => sessionStorage.getItem('kept')), 'yes', 'the browser kept the page, so this test saw the case');
  } finally {
    await real.close();
  }
});

test('the page has no white edge around it', async () => {
  await openState('sign-in');
  assert.equal(await page.evaluate(() => getComputedStyle(document.body).margin), '0px');
});

// A phone with the browser's bars, a tablet in both directions, a small laptop and a desktop.
const WINDOWS = [[390, 664], [412, 780], [768, 1024], [1024, 768], [1366, 650], [1920, 1080]];

for (const lang of ['en-US', 'ar-IQ', 'ku-IQ', 'ru-RU']) {
  test(`no screen scrolls or breaks a line without need (${lang})`, async () => {
    const queue = [...states];
    const found = [];
    const measure = async () => {
      const own = await browser.newPage({ reducedMotion: 'reduce' });
      for (let state; (state = queue.shift());) {
        await openState(state.id, { lang }, own);
        await own.addStyleTag({ content: '#open, #panel, #toast { display: none !important; }' });
        for (const [width, height] of WINDOWS) {
          await own.setViewportSize({ width, height });
          await own.evaluate(atRest);
          const problems = await own.evaluate(measureScreen);
          found.push(...problems.map((problem) => `${state.id} ${width}x${height}: ${problem}`));
        }
      }
      await own.close();
    };
    await Promise.all([measure(), measure(), measure(), measure()]);
    assert.deepEqual(found, []);
  });
}

// The card eases to its new height, also after the window changed. Measured before that, a screen looks too high.
async function atRest() {
  const viewport = document.querySelector('[data-part=viewport]');
  let same = 0;
  let before = 0;
  for (const end = performance.now() + 2000; same < 3 && performance.now() < end;) {
    await new Promise((resolve) => requestAnimationFrame(resolve));
    const height = document.scrollingElement.scrollHeight;
    same = height === before && !viewport.style.height ? same + 1 : 0;
    before = height;
  }
}

function measureScreen() {
  const problems = [];
  const { scrollHeight, scrollWidth } = document.scrollingElement;
  if (scrollHeight > innerHeight + 8) problems.push(`${scrollHeight - innerHeight} pixels higher than the window`);
  if (scrollWidth > innerWidth) problems.push(`${scrollWidth - innerWidth} pixels wider than the window`);
  if (!document.documentElement.lang.startsWith('en')) {
    const english = [...document.querySelectorAll('[data-screen].current [data-t], [data-part=resultTitle], [data-part=resultText], [data-part=resultAction]')]
      .filter((element) => element.getClientRects().length && /^[A-Za-z][\x20-\x7e…–\u2060]*$/.test(element.textContent.trim()));
    for (const element of english) problems.push(`"${element.textContent.trim()}" is not translated`);
  }
  // A box that hides what stands out of it needs room for the focus ring. Without it, a border can lose its last line too.
  for (const control of document.querySelectorAll('[data-screen].current :is(button, a, input, .notice)')) {
    const own = control.getBoundingClientRect();
    if (!own.width || getComputedStyle(control).visibility === 'hidden') continue;
    for (let box = control.parentElement; box && !box.matches('.card'); box = box.parentElement) {
      if (getComputedStyle(box).overflowY === 'visible') continue;
      const around = box.getBoundingClientRect();
      const room = Math.min(own.top - around.top, around.bottom - own.bottom, own.left - around.left, around.right - own.right);
      if (room < 4) problems.push(`${control.className || control.name || control.tagName} has ${room.toFixed(1)} pixels of room in ${box.className || box.dataset.part || box.tagName}`);
    }
  }
  for (const error of document.querySelectorAll('[data-screen].current .field-error.shown')) {
    const own = error.getBoundingClientRect();
    let next = error.closest('.field').nextElementSibling;
    while (next && !next.getBoundingClientRect().height) next = next.nextElementSibling;
    const room = next ? next.getBoundingClientRect().top - own.bottom : Infinity;
    if (room < 5) problems.push(`the error "${error.textContent}" is ${room.toFixed(1)} pixels above the next part`);
  }
  // "6-digit" and "two-factor" stay on one line, in every language.
  for (const element of document.querySelectorAll('[data-screen].current :is(h1, .lead, .hint, .caution, .caption, .notice-title, .notice-text, small)')) {
    const text = [...element.childNodes].find((node) => node.nodeType === 3 && /(?<![\p{L}\d-])[\p{L}\d]{1,3}-\u2060?\p{L}/u.test(node.data));
    if (!text || !element.getClientRects().length) continue;
    const at = /(?<![\p{L}\d-])[\p{L}\d]{1,3}-\u2060?\p{L}/u.exec(text.data);
    const range = document.createRange();
    range.setStart(text, at.index);
    range.setEnd(text, at.index + at[0].length);
    if (new Set([...range.getClientRects()].map((line) => Math.round(line.top))).size > 1) problems.push(`"${at[0]}…" breaks at its hyphen`);
  }
  if (innerWidth < 600) return problems;
  // A phone is narrow, so many texts need two lines. On anything larger, a text that fits on one line stays on one.
  for (const element of document.querySelectorAll('[data-screen].current :is(h1, .notice-title, code, .provider > span, .primary > span, .link > span, .field > span, .caption)')) {
    if (!element.getClientRects().length || !element.textContent.trim()) continue;
    const range = document.createRange();
    range.selectNodeContents(element);
    const lines = [...range.getClientRects()].filter((box) => box.width > 1).sort((a, b) => a.top - b.top).filter((box, index, all) => !index || box.top >= all[index - 1].bottom - 3).length;
    if (lines < 2) continue;
    const style = getComputedStyle(element);
    const room = Math.max(element.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight), element.tagName === 'CODE' ? Infinity : 0);
    element.style.whiteSpace = 'nowrap';
    const needed = range.getBoundingClientRect().width;
    element.style.whiteSpace = '';
    if (needed <= room || element.closest('button')) problems.push(`"${element.textContent.trim()}" is on ${lines} lines`);
  }
  return problems;
}
