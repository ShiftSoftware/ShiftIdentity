const ASSETS = '/_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/login/';
const LOGIN_JS = 'https://cdn.jsdelivr.net/npm/shift-login-js@latest/dist/index.js';
const SETTLE = 750;
const SLIDE = 750;
const SKELETON = 3000;
const bootStarted = performance.now();
const DEVICE_LETTERS = /^[BCDFGHJKLMNPQRSTVWXZ]{8}$/;
const RTL_LANGUAGES = ['ar', 'ku', 'ckb', 'fa', 'he', 'ur'];
const ROUTES = {
  'identity/login': 'login',
  'identity/auth/authcode': 'authCode',
  'identity/device': 'device',
  'identity/resetpassword': 'resetLink',
  'identity/verifyemail': 'verifyLink',
  'identity/sendresetpasswordlink': 'requestReset',
  'identity/sendemailverificationlink': 'requestVerification'
};
const PASSWORD_FAILURES = {
  tooShort: 'The password must be at least 15 characters long',
  tooLong: 'The password must not be longer than 128 characters',
  invalidText: 'The password contains characters that are not allowed',
  blocked: 'This password is too common or based on the username',
  sameAsCurrent: 'New Password can not be the same as the current password'
};
const ICONS = {
  success: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M9 16.2 4.8 12l-1.4 1.4L9 19 21 7l-1.4-1.4z"/></svg>',
  danger: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20m1 15h-2v-2h2zm0-4h-2V7h2z"/></svg>',
  device: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M21 3H3a2 2 0 0 0-2 2v12c0 1.1.9 2 2 2h5v2h8v-2h5a2 2 0 0 0 2-2V5a2 2 0 0 0-2-2m0 14H3V5h18z"/></svg>'
};
const EYE = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 4.5C7 4.5 2.7 7.6 1 12c1.7 4.4 6 7.5 11 7.5s9.3-3.1 11-7.5c-1.7-4.4-6-7.5-11-7.5M12 17a5 5 0 1 1 0-10 5 5 0 0 1 0 10m0-8a3 3 0 1 0 0 6 3 3 0 0 0 0-6"/></svg>';
const EYE_OFF = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 7a5 5 0 0 1 5 5c0 .6-.1 1.3-.4 1.8l2.9 2.9c1.5-1.3 2.7-2.9 3.4-4.7-1.7-4.4-6-7.5-11-7.5-1.4 0-2.7.3-4 .7l2.2 2.2c.6-.3 1.2-.4 1.9-.4M2 4.3l2.3 2.3.4.4A11.8 11.8 0 0 0 1 12c1.7 4.4 6 7.5 11 7.5 1.6 0 3-.3 4.4-.8l.4.4 2.9 2.9 1.3-1.3L3.3 3zm5.5 5.5 1.6 1.6-.1.6a3 3 0 0 0 3 3l.6-.1 1.6 1.6c-.7.3-1.4.5-2.2.5a5 5 0 0 1-5-5c0-.8.2-1.5.5-2.2m4.3-.8 3.2 3.2V12a3 3 0 0 0-3-3z"/></svg>';

const $ = (selector, root = document) => root.querySelector(selector);
const $$ = (selector, root = document) => [...root.querySelectorAll(selector)];
const viewOf = (name) => $(`[data-view="${name}"]`);

const state = {
  route: 'login',
  query: new URLSearchParams(location.search),
  config: {},
  site: {},
  dictionary: {},
  language: null,
  client: null,
  providers: { microsoft: false, google: false, microsoftDomains: [] },
  view: 'loading',
  skeleton: true,
  trail: [],
  emailMode: 'reset',
  passwordMode: 'change',
  link: null,
  device: null,
  appCode: null,
  username: ''
};

const ENGLISH = { 'The app is trying to access your account': "The app '{0}' is trying to access your account" };

const t = (text, ...values) => (state.dictionary[text] || text).replace(/\{(\d)\}/g, (_, index) => values[index] ?? '');

boot().catch((error) => {
  console.error(error);
  showResult({ tone: 'danger', title: "We couldn't reach the sign-in service.", text: 'Check your connection and try again in a moment.', action: 'Retry', onAction: () => location.reload() });
});

async function boot() {
  state.route = readRoute();
  const [config, LoginJS] = await Promise.all([loadConfig(), import(LOGIN_JS)]);
  state.config = config;
  state.site = (config.sites ?? []).find((site) => sameOrigin(site.origin)) ?? {};
  await useLanguage(chooseLanguage(), false);
  applyBranding();
  wireStatic();

  const factory = LoginJS.default ?? LoginJS;
  state.client = factory.create({
    identityUrl: (state.site.api ?? location.origin).replace(/\/api\/?$/, ''),
    pageUrl: location.origin,
    appId: 'identity',
    language: state.language?.culture,
    sessionStore: factory.tokenDtoStore({ cookieDomain: state.site.cookieDomain || undefined }),
    navigate: (url) => location.assign(url)
  });

  await ({
    login: startLogin,
    authCode: startAuthCode,
    device: startDevice,
    resetLink: () => startLink('reset'),
    verifyLink: () => startLink('verify'),
    requestReset: () => startEmailRequest('reset', false),
    requestVerification: () => startEmailRequest('verify', false)
  })[state.route]();
}

function readRoute() {
  const named = state.query.get('screen');
  const path = (named ?? location.pathname).replace(/^\/+|\/+$/g, '').toLowerCase();
  const match = Object.keys(ROUTES).find((route) => path === route || path.startsWith(route + '/'));
  return match ? ROUTES[match] : 'login';
}

async function loadConfig() {
  try {
    const response = await fetch('/identity-login.json', { cache: 'no-cache' });
    if (!response.ok) return {};
    const value = await response.json();
    return value && typeof value === 'object' ? value : {};
  } catch {
    return {};
  }
}

function sameOrigin(origin) {
  try {
    return new URL(origin).origin === location.origin;
  } catch {
    return false;
  }
}

function languages() {
  const list = Array.isArray(state.config.languages) && state.config.languages.length
    ? state.config.languages
    : [{ culture: 'en-US', label: 'English' }];
  return list.filter((item) => item && typeof item.culture === 'string').map((item) => ({
    culture: item.culture,
    label: item.label || item.culture,
    rtl: typeof item.rtl === 'boolean' ? item.rtl : RTL_LANGUAGES.includes(item.culture.split('-')[0].toLowerCase()),
    font: typeof item.font === 'string' ? item.font : null,
    headingFont: typeof item.headingFont === 'string' ? item.headingFont : null
  }));
}

function registerFonts() {
  if (registerFonts.done || !Array.isArray(state.config.fonts) || !('FontFace' in window)) return;
  registerFonts.done = true;
  for (const font of state.config.fonts) {
    if (!font || typeof font.family !== 'string' || typeof font.src !== 'string') continue;
    const descriptors = { display: 'swap' };
    if (font.weight !== undefined) descriptors.weight = String(font.weight);
    if (typeof font.style === 'string') descriptors.style = font.style;
    if (typeof font.unicodeRange === 'string') descriptors.unicodeRange = font.unicodeRange;
    document.fonts.add(new FontFace(font.family, 'url("' + encodeURI(font.src) + '")', descriptors));
  }
}

const fontStack = (family) => family ? '"' + family.replace(/["\\]/g, '') + '", ' : '';

function chooseLanguage() {
  const list = languages();
  const find = (culture) => culture && list.find((item) => item.culture.toLowerCase() === culture.toLowerCase());
  const requested = find(state.query.get('lang'));
  if (requested) return requested;
  try {
    const saved = JSON.parse(localStorage.getItem('ShiftSettings') ?? 'null')?.Language?.CultureName;
    if (find(saved)) return find(saved);
  } catch {}
  return list[0];
}

async function useLanguage(language, remember) {
  const code = language.culture.split('-')[0].toLowerCase();
  let dictionary = ENGLISH;
  if (code !== 'en') {
    try {
      const response = await fetch(ASSETS + 'i18n/' + code + '.json');
      if (response.ok) dictionary = await response.json();
    } catch {}
  }
  state.language = language;
  state.dictionary = dictionary;
  registerFonts();
  document.documentElement.style.setProperty('--language-font', fontStack(language.font));
  document.documentElement.style.setProperty('--language-heading-font', fontStack(language.headingFont ?? language.font));
  document.documentElement.lang = language.culture;
  document.documentElement.dir = language.rtl ? 'rtl' : 'ltr';
  if (remember) {
    let settings = {};
    try {
      settings = JSON.parse(localStorage.getItem('ShiftSettings') ?? '{}') ?? {};
    } catch {}
    settings.Language = { CultureName: language.culture, Label: language.label, RTL: language.rtl };
    localStorage.setItem('ShiftSettings', JSON.stringify(settings));
  }
  translate();
}

function translate(root = document) {
  for (const element of $$('[data-t]', root)) {
    const target = element.matches('button.reveal') ? null : element;
    if (target) target.textContent = t(element.dataset.t);
  }
  for (const element of $$('[data-label]', root)) element.setAttribute('aria-label', t(element.dataset.label));
  for (const button of $$('[data-reveal]', root)) {
    const input = button.parentElement.querySelector('input');
    button.setAttribute('aria-label', t(input.type === 'password' ? 'Show' : 'Hide'));
  }
  $('#language-label').textContent = (state.language?.culture ?? 'en').split('-')[0];
  for (const option of $$('#language-menu button')) option.setAttribute('aria-selected', String(option.dataset.culture === state.language?.culture));
  document.title = state.config.title ? t(state.config.title) : t('Login');
  refreshDynamicText();
}

function applyBranding() {
  const { title, logo, primaryColor } = state.config;
  if (typeof primaryColor === 'string' && /^#[0-9a-f]{3,8}$/i.test(primaryColor)) {
    document.documentElement.style.setProperty('--primary', primaryColor);
  }
  const image = $('#logo');
  if (typeof logo === 'string' && logo) {
    image.src = logo;
    image.alt = title ?? '';
    image.hidden = false;
  }
  $('#brand-name').textContent = typeof title === 'string' ? title : '';
  if (typeof state.config.footnote === 'string') $('#footnote').textContent = state.config.footnote;

  const list = languages();
  if (list.length > 1) {
    $('#language').hidden = false;
    $('#language-menu').replaceChildren(...list.map((language) => {
      const item = document.createElement('li');
      const button = document.createElement('button');
      button.type = 'button';
      button.setAttribute('role', 'option');
      button.dataset.culture = language.culture;
      button.textContent = language.label;
      button.addEventListener('click', async () => {
        closeLanguageMenu();
        await useLanguage(language, true);
      });
      item.append(button);
      return item;
    }));
  }
  translate();
}

function closeLanguageMenu() {
  $('#language').classList.remove('open');
  $('#language-button').setAttribute('aria-expanded', 'false');
}

function wireStatic() {
  $('#language-button').addEventListener('click', (event) => {
    event.stopPropagation();
    const open = $('#language').classList.toggle('open');
    $('#language-button').setAttribute('aria-expanded', String(open));
    if (open) $('#language-menu button[aria-selected="true"]')?.focus();
  });
  document.addEventListener('click', (event) => {
    if (!$('#language').contains(event.target)) closeLanguageMenu();
  });
  document.addEventListener('keydown', (event) => {
    if (event.key === 'Escape') closeLanguageMenu();
  });

  for (const button of $$('[data-reveal]')) {
    button.innerHTML = EYE;
    button.addEventListener('click', () => {
      const input = button.parentElement.querySelector('input');
      input.type = input.type === 'password' ? 'text' : 'password';
      button.innerHTML = input.type === 'password' ? EYE : EYE_OFF;
      translate(button.parentElement);
    });
  }

  for (const button of $$('[data-go]')) button.addEventListener('click', () => go(button.dataset.go));
  $('#back').addEventListener('click', () => history.state?.loginView ? history.back() : goBack());
  addEventListener('popstate', () => goBack(true));

  for (const input of $$('.field.code input[inputmode="numeric"]')) {
    input.addEventListener('input', () => {
      input.value = input.value.replace(/\D/g, '').slice(0, 8);
      if (input.value.length === 6 && !input.closest('form').classList.contains('working')) input.form.requestSubmit();
    });
  }
  const deviceInput = $('#device-form input');
  deviceInput.addEventListener('input', () => {
    const letters = deviceInput.value.toUpperCase().replace(/[^A-Z]/g, '').slice(0, 8);
    deviceInput.value = letters.length > 4 ? letters.slice(0, 4) + '-' + letters.slice(4) : letters;
  });

  const strength = $('#new-password-form .strength');
  $('#new-password-form input[name="password"]').addEventListener('input', (event) => {
    const value = event.target.value;
    const length = [...value].length;
    const level = length === 0 ? 0 : length < 15 ? 1 : length < 20 ? 2 : new Set(value).size > 8 ? 4 : 3;
    strength.dataset.level = String(level);
  });

  $('#copy-key').addEventListener('click', async () => {
    try {
      await navigator.clipboard.writeText($('#setup-key').dataset.key);
      $('#copy-key').classList.add('copied');
      setTimeout(() => $('#copy-key').classList.remove('copied'), 1600);
    } catch {}
  });

  for (const input of $$('input')) input.addEventListener('input', () => clearInvalid(input));

  $('#sign-in-form').addEventListener('submit', submitSignIn);
  $('#mfa-form').addEventListener('submit', (event) => submitCode(event, (code) => state.client.completeMfa(code)));
  $('#enroll-form').addEventListener('submit', (event) => submitCode(event, (code) => state.client.confirmAuthenticator(code)));
  $('#password-form').addEventListener('submit', submitPassword);
  $('#new-password-form').addEventListener('submit', submitNewPassword);
  $('#recovery-form').addEventListener('submit', submitRecovery);
  $('[data-view="reset"] form').addEventListener('submit', submitEmailRequest);
  $('#send-verification').addEventListener('click', sendVerificationFromStep);
  for (const button of $$('[data-provider]')) button.addEventListener('click', () => startProvider(button));
  $('#allow').addEventListener('click', allowApp);
  $('#deny').addEventListener('click', () => location.assign('/'));
  $('#switch-account').addEventListener('click', switchAccount);
  $('#verify-email').addEventListener('click', submitEmailVerification);
  $('#device-form').addEventListener('submit', submitDeviceCode);
  $('#device-continue').addEventListener('click', () => show('deviceAccount'));
  $('#device-deny').addEventListener('click', denyDevice);
  $('#device-account-form').addEventListener('submit', approveDevice);
}

function show(name, { back = false, keepTrail = false } = {}) {
  closeLanguageMenu();
  const from = state.view;
  if (!keepTrail && !back && from !== name && ['access', 'reset', 'recovery'].includes(name) && ['signIn', 'access'].includes(from)) {
    state.trail.push(from);
    history.pushState({ loginView: name }, '');
  }
  if (!['access', 'reset', 'recovery'].includes(name)) state.trail = [];
  state.view = name;

  $('#back').classList.toggle('shown', state.trail.length > 0);
  if (state.skeleton) {
    clearTimeout(show.unveil);
    show.unveil = setTimeout(unveil, Math.max(0, SKELETON - (performance.now() - bootStarted)));
    return;
  }

  const viewport = $('#viewport');
  const outgoing = viewOf(from);
  const incoming = viewOf(name);
  if (outgoing === incoming) {
    focusView(incoming);
    return;
  }
  const startHeight = viewport.offsetHeight;
  viewport.style.height = startHeight + 'px';

  for (const view of $$('.view')) {
    view.classList.remove('entering', 'leaving', 'backward');
    view.inert = view !== incoming;
  }
  if (outgoing) {
    outgoing.classList.remove('current');
    outgoing.classList.add('leaving');
    if (back) outgoing.classList.add('backward');
  }
  incoming.classList.add('current', 'entering');
  if (back) incoming.classList.add('backward');
  incoming.inert = false;
  $('#card').setAttribute('aria-busy', String(name === 'loading' || name === 'working'));
  $('#back').classList.toggle('shown', state.trail.length > 0);

  const endHeight = incoming.offsetHeight;
  requestAnimationFrame(() => {
    viewport.style.height = endHeight + 'px';
  });
  clearTimeout(show.timer);
  show.timer = setTimeout(() => {
    viewport.style.height = '';
    outgoing?.classList.remove('leaving', 'backward');
    incoming.classList.remove('entering', 'backward');
  }, SLIDE + 40);
  focusView(incoming);
}

function unveil() {
  state.skeleton = false;
  const viewport = $('#viewport');
  const skeleton = viewOf('loading');
  const incoming = viewOf(state.view);
  viewport.style.height = viewport.offsetHeight + 'px';
  for (const view of $$('.view')) view.inert = view !== incoming;
  skeleton.classList.remove('current');
  skeleton.classList.add('unveiling');
  incoming.classList.add('current');
  $('#card').setAttribute('aria-busy', String(state.view === 'working'));
  const endHeight = incoming.offsetHeight;
  requestAnimationFrame(() => { viewport.style.height = endHeight + 'px'; });
  setTimeout(() => {
    viewport.style.height = '';
    skeleton.classList.remove('unveiling');
  }, SLIDE + 40);
  focusView(incoming);
}

function focusView(view) {
  requestAnimationFrame(() => {
    if (view.contains(document.activeElement) && document.activeElement.matches('input, button')) return;
    const input = $('input:not([hidden]):not([type="hidden"])', view);
    if (input && matchMedia('(pointer: fine)').matches) input.focus({ preventScroll: true });
    else $('h1', view)?.focus({ preventScroll: true });
  });
}

function go(name) {
  if (name === 'signIn') {
    state.trail = [];
    clearNotices();
    show('signIn', { back: true });
    return;
  }
  if (name === 'reset') {
    state.emailMode = 'reset';
    refreshDynamicText();
  }
  show(name);
}

function goBack(fromHistory = false) {
  if (state.trail.length === 0) return;
  const previous = state.trail.pop();
  if (!fromHistory && history.state?.loginView) history.back();
  void state.client?.cancelStep();
  show(previous, { back: true, keepTrail: true });
  $('#back').classList.toggle('shown', state.trail.length > 0);
}

function refreshDynamicText() {
  const verification = state.emailMode === 'verify';
  const resetTitle = $('[data-view="reset"] h1');
  if (resetTitle) resetTitle.textContent = t(verification ? 'Verify your email' : 'Reset your password');
  $('#sent-text').textContent = t(verification
    ? 'Look for a verification email in your inbox. It may take a few minutes to arrive. Check your spam folder too.'
    : 'Look for a password reset email in your inbox. It may take a few minutes to arrive. Check your spam folder too.');
  $('#password-lead').textContent = t(state.passwordMode === 'enroll'
    ? 'Enter your password to start setting up an authenticator app.'
    : 'Enter the password you use now. Then you can choose a new one.');
  $('#new-password-title').textContent = t(state.link ? 'Choose a new password' : 'You must change your password');
  const target = $('#new-password-target');
  target.hidden = !state.link?.maskedTarget;
  target.textContent = state.link?.maskedTarget ?? '';
  $('#verify-target').textContent = state.link?.maskedTarget ?? '';
  if (state.device) {
    bold($('#device-question'), t('{0} is asking to sign in.'), state.device.clientName);
    $('#device-account-title').textContent = t('Which account should {0} use?', state.device.clientName);
    $('#device-code').textContent = state.device.userCode;
  }
  if (state.appCode) {
    $('#consent-title').textContent = t('The app is trying to access your account', state.appCode.appName);
    $('#consent-initial').textContent = initial(state.appCode.appName);
    const user = state.client?.getUser();
    $('#consent-user').textContent = initial(user?.fullName || user?.username || '?');
    bold($('#consent-account'), t('Signed in as {0}'), user?.fullName || user?.username || '');
  }
  if (state.result) applyResult();
}

function bold(element, template, ...values) {
  element.replaceChildren();
  const parts = template.split(/(\{\d\})/);
  for (const part of parts) {
    const match = /^\{(\d)\}$/.exec(part);
    if (match) {
      const strong = document.createElement('strong');
      strong.textContent = values[Number(match[1])] ?? '';
      element.append(strong);
    } else if (part) {
      element.append(part);
    }
  }
}

const initial = (name) => (name.trim()[0] ?? '?').toUpperCase();

function notice(view, { title = '', text = '', reference = '', link = null, tone = 'error', slot = 'error' }) {
  const target = $(`[data-notice="${slot}"]`, viewOf(view));
  if (!target) return;
  let region = $('.notice-region', target);
  if (!region) {
    region = $('#notice').content.firstElementChild.cloneNode(true);
    target.append(region);
  }
  const box = $('.notice', region);
  box.className = 'notice ' + (tone === 'error' ? '' : tone);
  box.setAttribute('role', tone === 'error' ? 'alert' : 'status');
  $('.notice-title', region).textContent = title ? t(title) : '';
  $('.notice-text', region).textContent = text ? t(text) : '';
  $('.notice-reference', region).textContent = reference ? t('Error reference') + ': ' + reference : '';
  const anchor = $('.notice-link', region);
  anchor.textContent = link ? t(link.text) : '';
  if (link) anchor.href = link.href;
  else anchor.removeAttribute('href');
  requestAnimationFrame(() => region.classList.add('open'));
  if (tone === 'error' && state.view === view) {
    const card = $('#card');
    card.classList.remove('failed');
    void card.offsetWidth;
    card.classList.add('failed');
  }
}

function clearNotices(view) {
  for (const region of $$('.notice-region', view ? viewOf(view) : document)) {
    region.classList.remove('open');
    setTimeout(() => {
      if (!region.classList.contains('open')) region.remove();
    }, SETTLE);
  }
}

async function working(button, task) {
  const form = button.closest('form') ?? button.closest('.view');
  const controls = $$('input, button', form);
  const disabled = controls.map((control) => control.disabled);
  form.classList.add('working');
  button.classList.add('busy');
  controls.forEach((control) => { control.disabled = true; });
  try {
    return await task();
  } finally {
    form.classList.remove('working');
    button.classList.remove('busy');
    controls.forEach((control, index) => { control.disabled = disabled[index]; });
  }
}

function invalid(input, message = 'This field is required.') {
  const field = input.closest('.field');
  let error = $('.field-error', field);
  if (!error) {
    error = document.createElement('span');
    error.className = 'field-error';
    error.id = 'error-' + Math.random().toString(36).slice(2);
    error.setAttribute('role', 'alert');
    field.append(error);
    input.setAttribute('aria-describedby', error.id);
  }
  error.textContent = t(message);
  error.title = error.textContent;
  input.setAttribute('aria-invalid', 'true');
  requestAnimationFrame(() => error.classList.add('shown'));
  input.focus();
}

function clearInvalid(input) {
  input.removeAttribute('aria-invalid');
  $('.field-error', input.closest('.field'))?.classList.toggle('shown', false);
}

function unavailableNotice(view, result, reference = 'LOGIN-SERVICE') {
  notice(view, {
    title: "We couldn't reach the sign-in service.",
    text: 'Check your connection and try again in a moment.',
    reference: result?.status ? reference + '-' + result.status : reference
  });
}

function localReturnPath(value) {
  if (typeof value !== 'string' || !value) return '/';
  const path = value.trim().replace(/^\/+/, '');
  if (/^[a-z][a-z0-9+.-]*:/i.test(path) || path.includes('\\') || value.trim().startsWith('//') || /[\u0000-\u001f]/.test(path)) return '/';
  return '/' + path;
}

function pagePath(route, query = '') {
  const pretty = '/' + route;
  const here = location.pathname.replace(/\/+$/, '').toLowerCase();
  if (Object.keys(ROUTES).some((known) => here === '/' + known || here.startsWith('/' + known + '/'))) return pretty + (query ? '?' + query : '');
  const params = new URLSearchParams(query);
  params.set('screen', route);
  return location.pathname + '?' + params;
}

async function startLogin() {
  const providerReturn = /(^#|&)(microsoft|google)(-error)?=/.test(location.hash);
  const view = state.query.get('view');
  const link = state.query.get('securityLink');

  if (!providerReturn && state.client.getUser()) {
    const token = await state.client.getToken();
    if (token.kind === 'tokenAvailable') {
      location.replace(localReturnPath(state.query.get('ReturnUrl')));
      return;
    }
  }

  await showSignIn();
  if (link === 'reset') notice('signIn', { text: 'Password reset. Sign in with your new password.', tone: 'success', slot: 'info' });
  if (link === 'verification') notice('signIn', { text: 'Your email is verified. You can now sign in.', tone: 'success', slot: 'info' });
  if (view === 'access' || view === 'recovery') show(view);
  if (view === 'reset') go('reset');
  if (view === 'verification') startEmailRequest('verify', true);

  if (providerReturn) {
    show('working');
    $('#working-title').textContent = t('Signing in…');
    const result = await state.client.handleProviderReturn();
    history.replaceState(history.state, '', location.pathname + location.search);
    if (result) {
      state.providerReturnUrl = result.returnUrl;
      await afterSignInAttempt(result, result.provider);
    } else {
      show('signIn', { back: true });
    }
  }
}

async function showSignIn() {
  const providers = state.client.getProviders();
  show('signIn');
  state.providers = await providers;
  const any = state.providers.microsoft || state.providers.google;
  $('[data-provider="microsoft"]').hidden = !state.providers.microsoft;
  $('[data-provider="google"]').hidden = !state.providers.google;
  $('#providers-region').classList.toggle('open', any);
}

async function submitSignIn(event) {
  event.preventDefault();
  const form = event.currentTarget;
  const username = form.username.value.trim();
  const password = form.password.value;
  if (!username) return invalid(form.username, 'Enter the username.');
  if (!password) return invalid(form.password, 'Enter the password.');
  state.username = username;
  clearNotices('signIn');

  const domain = username.includes('@') ? username.slice(username.lastIndexOf('@') + 1).toLowerCase() : '';
  if (domain && state.providers.microsoftDomains.some((item) => item.toLowerCase() === domain)) {
    return signInFailure({ kind: 'refused', reason: 'passwordSignInDisabled' });
  }
  const result = await working($('button.primary', form), () => state.client.signIn({ username, password }));
  if (result.kind === 'refused' || result.kind === 'temporarilyUnavailable') form.password.value = '';
  await afterSignInAttempt(result);
}

async function afterSignInAttempt(result, provider = null) {
  state.provider = provider;
  switch (result.kind) {
    case 'signedIn':
      return signedIn();
    case 'mfaRequired':
      $('#mfa-form').reset();
      return show('mfa');
    case 'stepRequired':
      return stepRequired(result);
    case 'returnToLogin':
      await showSignIn();
      return notice('signIn', { text: 'Authenticator recovery completed. Sign in with your password and a new code from your authenticator.', tone: 'success', slot: 'info' });
    default:
      if (state.view !== 'signIn') await showSignIn();
      return signInFailure(result);
  }
}

function signInFailure(result) {
  const provider = state.provider;
  const reason = result.kind === 'temporarilyUnavailable' ? 'unavailable' : result.reason;
  const providerName = provider === 'google' ? 'Google' : 'Microsoft';
  const message = {
    unavailable: "We couldn't reach the sign-in service.",
    passwordSignInDisabled: "Your account signs in with your organization's Microsoft account.",
    providerNotAllowedForAccount: "Your account signs in with your organization's Microsoft account.",
    providerAccountNotFound: provider === 'google' ? "No account uses this Google account's email." : "No account uses this Microsoft account's email.",
    providerEmailUnverified: provider === 'google' ? "Google can't confirm this account's email." : "Microsoft didn't confirm this account's email."
  }[reason] ?? (reason === 'accountUnavailable' && provider ? "This account can't sign in."
    : provider ? providerName + ' sign-in didn\'t complete.'
      : ['invalidProof', 'accountUnavailable'].includes(reason) ? 'Username or password is incorrect.'
        : reason === 'attemptsExhausted' ? 'Too many attempts. Wait a few minutes and try again.'
          : "We couldn't sign you in.");
  const hint = {
    unavailable: 'Check your connection and try again in a moment.',
    passwordSignInDisabled: state.providers.microsoft ? 'Choose Sign in with Microsoft. Your account has no password here.' : "This app doesn't offer Microsoft sign-in yet, so your account can't sign in here.",
    providerNotAllowedForAccount: "Choose Sign in with Microsoft and use your organization's account, not a personal or other account.",
    providerAccountNotFound: 'Sign in with your username and password, or ask your administrator to put this email on your account.',
    providerEmailUnverified: 'Sign in with your username and password instead.'
  }[reason] ?? (reason === 'accountUnavailable' && provider ? 'Contact your administrator.'
    : provider ? 'Try again. If the problem continues, share this error reference with your administrator.'
      : ['invalidProof', 'accountUnavailable', 'attemptsExhausted'].includes(reason) ? 'Try again, or get help accessing your account.'
        : 'Try again in a moment. If the problem continues, share this error reference with your administrator.');
  const reference = reason === 'unavailable' ? 'LOGIN-SERVICE' : provider ? provider.toUpperCase() + '-' + reason.toUpperCase() : 'LOGIN-REFUSED';
  const guide = typeof state.config.helpGuideUrl === 'string' && state.config.helpGuideUrl ? { text: 'Read the sign-in guide', href: state.config.helpGuideUrl } : null;
  notice('signIn', { title: message, text: hint, reference, link: guide });
}

function stepRequired(result) {
  const purposeText = {
    passwordChange: 'Additional account verification is required before the password can be changed.',
    mfaEnrollment: 'Additional account verification is required before the authenticator can be changed.',
    mfaReplacement: 'Additional account verification is required before the authenticator can be changed.'
  };
  if (result.step === 'passwordChange' && result.canContinue) {
    state.link = null;
    refreshDynamicText();
    $('#new-password-form').reset();
    $('#new-password-form .strength').dataset.level = '0';
    $('#new-password-form input[name="username"]').value = state.username;
    show('newPassword');
  } else if (result.step === 'password' && result.canContinue) {
    state.passwordMode = result.purpose === 'mfaEnrollment' ? 'enroll' : 'change';
    refreshDynamicText();
    $('#password-form').reset();
    show('password');
  } else if (result.step === 'mfaEnrollment' && result.canContinue && result.authenticator) {
    $('#qr').innerHTML = result.authenticator.svg.trim().startsWith('<svg') ? result.authenticator.svg : '';
    const key = result.authenticator.secret.replace(/\s/g, '');
    $('#setup-key').dataset.key = key;
    $('#setup-key').textContent = key.replace(/(.{4})/g, '$1 ').trim();
    $('#enroll-form').reset();
    show('enroll');
    if (result.purpose === 'mfaRecovery' || result.purpose === 'login') {
      notice('enroll', { text: 'You must set up two-factor authentication to continue', tone: 'info' });
    }
  } else if (result.step === 'emailVerification') {
    show('verifyStep');
  } else if (result.step === 'mfaRecovery') {
    showResult({
      tone: 'danger',
      title: 'Authenticator recovery is required',
      text: 'An administrator reset your authenticator app. Ask them for a recovery code. The next time you sign in, you enter it with your password and then set up a new authenticator app.',
      action: 'Recover your authenticator app',
      onAction: () => { state.trail = ['signIn']; show('recovery', { keepTrail: true }); }
    });
  } else {
    showResult({
      tone: 'danger',
      title: 'Additional authentication required',
      text: purposeText[result.purpose] ?? 'Additional account verification is required before signing in.',
      action: 'Back to login',
      onAction: () => go('signIn')
    });
  }
  if (result.passwordChanged && state.view !== 'result') {
    notice(state.view, { text: 'Password changed. Additional account verification is required before signing in.', tone: 'success', slot: 'error' });
  } else if (result.authenticatorChanged && state.view !== 'result') {
    notice(state.view, { text: 'Authenticator updated. Additional account verification is required before signing in.', tone: 'success', slot: 'error' });
  }
}

async function signedIn() {
  if (state.route === 'authCode') return issueAppCode();
  show('working');
  $('#working-title').textContent = t('Signing in…');
  location.assign(localReturnPath(state.providerReturnUrl || state.query.get('ReturnUrl')));
}

async function submitCode(event, send) {
  event.preventDefault();
  const form = event.currentTarget;
  const view = form.closest('.view').dataset.view;
  const code = form.code.value.trim();
  if (!/^\d{6,8}$/.test(code)) return invalid(form.code, 'Enter the code the app shows, using digits only.');
  clearNotices(view);
  const result = await working($('button.primary', form), () => send(code));
  stepFailureOr(view, result, () => {
    form.code.value = '';
    notice(view, { title: 'That password or code was not accepted. Try again.' });
    form.code.focus();
  });
}

async function submitPassword(event) {
  event.preventDefault();
  const form = event.currentTarget;
  if (!form.password.value) return invalid(form.password, 'Enter the password.');
  clearNotices('password');
  const result = await working($('button.primary', form), () => state.client.confirmPassword(form.password.value));
  stepFailureOr('password', result, () => {
    form.password.value = '';
    notice('password', { title: 'That password or code was not accepted. Try again.' });
    form.password.focus();
  });
}

async function submitNewPassword(event) {
  event.preventDefault();
  const form = event.currentTarget;
  const password = form.password.value;
  if (!password) return invalid(form.password, 'Enter the password.');
  if (password !== form.confirm.value) return invalid(form.confirm, 'Passwords must match.');
  clearNotices('newPassword');
  if (state.link) {
    const result = await working($('button.primary', form), () => state.client.completePasswordReset(state.link.handle, password));
    if (result.kind === 'passwordReset') {
      state.link = null;
      history.replaceState(null, '', pagePath('Identity/login', 'securityLink=reset'));
      state.route = 'login';
      state.query = new URLSearchParams('securityLink=reset');
      await showSignIn();
      notice('signIn', { text: 'Password reset. Sign in with your new password.', tone: 'success', slot: 'info' });
      return;
    }
    return newPasswordFailure(result, () => linkFailure(result));
  }
  const result = await working($('button.primary', form), () => state.client.changePassword(password));
  stepFailureOr('newPassword', result, () => {});
}

function newPasswordFailure(result, otherwise) {
  if (result.kind === 'refused' && result.reason === 'invalidNewPassword') {
    notice('newPassword', {
      title: PASSWORD_FAILURES[result.passwordFailure] ?? 'Choose a password that meets the password requirements and try again.',
      text: 'Use 15–128 characters. Spaces and Unicode are allowed. Choose a different password that is not common or based on your username.'
    });
    invalid($('#new-password-form input[name="password"]'));
    return;
  }
  if (result.kind === 'temporarilyUnavailable') return unavailableNotice('newPassword', result);
  otherwise();
}

function stepFailureOr(view, result, onWrongCode) {
  if (['signedIn', 'mfaRequired', 'stepRequired', 'returnToLogin'].includes(result.kind)) return afterSignInAttempt(result, state.provider);
  if (result.kind === 'temporarilyUnavailable') return unavailableNotice(view, result);
  if (result.reason === 'invalidProof') return onWrongCode();
  if (result.reason === 'invalidNewPassword') return newPasswordFailure(result, () => {});
  if (result.reason === 'attemptsExhausted') {
    return showResult({ tone: 'danger', title: "We couldn't sign you in.", text: 'Too many attempts. Wait a few minutes and try again.', action: 'Back to login', onAction: () => go('signIn') });
  }
  showResult({
    tone: 'danger',
    title: "We couldn't sign you in.",
    text: result.reason === 'expired' || result.reason === 'noPendingSignIn' ? 'Your session has expired. Please log in again.' : 'Sign-in could not be completed. Try again.',
    action: 'Back to login',
    onAction: () => go('signIn')
  });
}

async function submitRecovery(event) {
  event.preventDefault();
  const form = event.currentTarget;
  for (const name of ['username', 'password', 'code']) {
    if (!form[name].value.trim()) return invalid(form[name]);
  }
  clearNotices('recovery');
  const result = await working($('button.primary', form), () => state.client.recoverAuthenticator({
    username: form.username.value, password: form.password.value, recoveryCode: form.code.value
  }));
  if (result.kind === 'temporarilyUnavailable') return unavailableNotice('recovery', result);
  if (result.kind === 'refused') {
    form.password.value = '';
    return notice('recovery', {
      title: result.reason === 'attemptsExhausted' ? 'Too many attempts. Wait a few minutes and try again.' : 'Recovery could not be verified. Check your password and recovery code, or ask the administrator for a new code.'
    });
  }
  await afterSignInAttempt(result);
}

function startEmailRequest(mode, fromSignIn) {
  state.emailMode = mode;
  refreshDynamicText();
  if (fromSignIn) {
    show('reset');
  } else {
    state.trail = [];
    show('reset', { keepTrail: true });
  }
}

async function submitEmailRequest(event) {
  event.preventDefault();
  const form = event.currentTarget;
  const identifier = form.identifier.value.trim();
  if (!identifier) return invalid(form.identifier, 'Enter your username or saved email address.');
  clearNotices('reset');
  const send = state.emailMode === 'verify' ? state.client.requestEmailVerification : state.client.requestPasswordReset;
  const result = await working($('button.primary', form), () => send(identifier));
  emailResult('reset', result);
}

async function sendVerificationFromStep(event) {
  state.emailMode = 'verify';
  refreshDynamicText();
  clearNotices('verifyStep');
  const result = await working(event.currentTarget, () => state.client.requestEmailVerification(state.username));
  emailResult('verifyStep', result);
}

function emailResult(view, result) {
  if (result.kind === 'emailRequested') {
    state.trail = [];
    return show('sent');
  }
  if (result.kind === 'temporarilyUnavailable') return notice(view, { title: 'Email requests are unavailable right now. Please wait and try again.' });
  notice(view, { title: result.reason === 'attemptsExhausted' ? 'Too many attempts. Wait a few minutes and try again.' : 'The request could not be completed. Please try again.' });
}

async function startProvider(button) {
  clearNotices('signIn');
  const returnUrl = state.route === 'authCode'
    ? location.pathname.replace(/^\/+/, '') + location.search
    : state.query.get('ReturnUrl') ?? '';
  const result = await working(button, () => state.client.signInWithProvider(button.dataset.provider, { returnUrl }));
  if (result.kind === 'redirecting') {
    button.classList.add('busy');
    button.disabled = true;
    return;
  }
  state.provider = button.dataset.provider;
  signInFailure(result);
}

async function startAuthCode() {
  const appId = state.query.get('AppId') ?? state.query.get('appId');
  const codeChallenge = state.query.get('CodeChallenge') ?? state.query.get('codeChallenge');
  if (!appId || !codeChallenge) {
    return showResult({ tone: 'danger', title: "We couldn't sign you in.", text: 'The request could not be completed. Please try again.', action: 'Go to login', onAction: () => location.assign(pagePath('Identity/login')) });
  }
  if (!state.client.getUser()) return showSignIn();
  return issueAppCode();
}

async function issueAppCode() {
  show('working');
  $('#working-title').textContent = t('Signing in…');
  const result = await state.client.createAppCode({
    appId: state.query.get('AppId') ?? state.query.get('appId'),
    codeChallenge: state.query.get('CodeChallenge') ?? state.query.get('codeChallenge'),
    returnUrl: state.query.get('ReturnUrl') ?? state.query.get('returnUrl') ?? ''
  });
  if (result.kind === 'appCode') {
    state.appCode = result;
    if ((state.query.get('NoNeedAuthCode') ?? '').toLowerCase() === 'true') {
      const base = result.redirectUri.replace(/\/+$/, '');
      return location.assign(result.returnUrl ? base + '/' + result.returnUrl.replace(/^\/+/, '') : result.redirectUri);
    }
    refreshDynamicText();
    return show('consent');
  }
  if (result.kind === 'signInRequired') {
    await showSignIn();
    return notice('signIn', { text: 'Your session has expired. Please log in again.', tone: 'info', slot: 'info' });
  }
  if (result.kind === 'temporarilyUnavailable') {
    return showResult({ tone: 'danger', title: "We couldn't reach the sign-in service.", text: 'Check your connection and try again in a moment.', action: 'Retry', onAction: issueAppCode });
  }
  showResult({ tone: 'danger', title: "We couldn't sign you in.", text: result.serverMessage || 'The request could not be completed. Please try again.', raw: !!result.serverMessage, action: 'Retry', onAction: issueAppCode });
}

async function allowApp(event) {
  await working(event.currentTarget, async () => {
    location.assign(state.appCode.callbackUrl);
    await new Promise(() => {});
  });
}

async function switchAccount() {
  await state.client.signOut();
  state.appCode = null;
  $('#sign-in-form').reset();
  await showSignIn();
}

async function startLink(kind) {
  const fragment = new URLSearchParams(location.hash.slice(1));
  const grant = fragment.get('grant');
  const purpose = fragment.get('purpose') ?? '';
  history.replaceState(history.state, '', location.pathname + location.search);
  const purposes = kind === 'verify' ? { EmailVerify: 'emailVerify' } : { PasswordResetEmail: 'passwordResetEmail', PasswordResetManual: 'passwordResetManual' };
  if (!grant || !purposes[purpose]) return linkFailure({ kind: 'refused', reason: 'invalidGrant' }, kind);

  show('working');
  $('#working-title').textContent = t('Checking your link…');
  const result = await state.client.openSecurityLink({ grant, purpose: purposes[purpose] });
  if (result.kind !== 'linkOpened') return linkFailure(result, kind);
  state.link = result;
  refreshDynamicText();
  if (kind === 'verify') return show('linkVerify');
  $('#new-password-form').reset();
  $('#new-password-form .strength').dataset.level = '0';
  show('newPassword');
}

function linkFailure(result, kind = state.link?.purpose === 'emailVerify' ? 'verify' : 'reset') {
  state.link = null;
  if (result.kind === 'temporarilyUnavailable') {
    return showResult({ tone: 'danger', title: "We couldn't reach the sign-in service.", text: 'The link could not be opened. Please reopen it and try again.', action: 'Retry', onAction: () => location.reload() });
  }
  showResult({
    tone: 'danger',
    title: "This link can't be used",
    text: 'This link is invalid, expired or has been replaced. Request a new link.',
    action: 'Request a new link',
    onAction: () => startEmailRequest(kind, false)
  });
}

async function submitEmailVerification(event) {
  clearNotices('linkVerify');
  const result = await working(event.currentTarget, () => state.client.completeEmailVerification(state.link.handle));
  if (result.kind === 'emailVerified') {
    const target = result.redirectUrl;
    state.link = null;
    return showResult({
      tone: 'success',
      title: 'Email verified',
      text: 'Your email is verified. You can now sign in.',
      action: 'Go to login',
      onAction: () => location.assign(target || pagePath('Identity/login', 'securityLink=verification'))
    });
  }
  if (result.kind === 'temporarilyUnavailable') return unavailableNotice('linkVerify', result);
  linkFailure(result, 'verify');
}

function showResult(result) {
  state.result = result;
  applyResult();
  show('result');
}

function applyResult() {
  const result = state.result;
  const icon = $('#result-icon');
  icon.className = 'hero-icon ' + (result.tone ?? '');
  icon.innerHTML = result.icon ?? ICONS[result.tone] ?? ICONS.danger;
  $('#result-title').textContent = t(result.title);
  if (result.bold) bold($('#result-text'), t(result.text), ...result.bold);
  else $('#result-text').textContent = result.raw ? result.text : t(result.text);
  $('#result-action-label').textContent = t(result.action);
  $('#result-action').onclick = () => {
    state.result = null;
    result.onAction();
  };
}

async function startDevice() {
  const code = (state.query.get('code') ?? '').toUpperCase().replace(/[^A-Z]/g, '');
  if (DEVICE_LETTERS.test(code)) {
    show('working');
    $('#working-title').textContent = t('Checking the code…');
    return deviceAnswer(await state.client.readDevice(code), 'deviceEntry');
  }
  show('deviceEntry');
}

async function submitDeviceCode(event) {
  event.preventDefault();
  const form = event.currentTarget;
  const code = form.code.value.toUpperCase().replace(/[^A-Z]/g, '');
  clearNotices('deviceEntry');
  if (!DEVICE_LETTERS.test(code)) return invalid(form.code, 'Enter the code shown on the device.');
  const result = await working($('button.primary', form), () => state.client.readDevice(code));
  deviceAnswer(result, 'deviceEntry');
}

function deviceAnswer(result, view) {
  if (result.kind === 'device') {
    state.device = result;
    refreshDynamicText();
    if (result.state === 'pending') {
      $('#device-account-form').reset();
      return show('deviceCheck');
    }
    if (result.state === 'approved' && view === 'deviceAccount') {
      return showResult({ tone: 'success', icon: ICONS.success, title: 'Done', text: '{0} is signed in as {1}.', bold: [result.clientName, result.accountName ?? ''], action: 'Enter another code', onAction: resetDevice });
    }
    if (result.state === 'denied' && view === 'deviceCheck') {
      return showResult({ tone: 'danger', icon: ICONS.device, title: 'Device not signed in', text: 'The device will not be signed in with this code.', action: 'Enter another code', onAction: resetDevice });
    }
    const text = {
      approved: 'This code was already used to sign the device in.',
      consumed: 'This code was already used to sign the device in.',
      denied: 'This code was refused. Start again on the device.',
      expired: 'This code has expired. Start again on the device.'
    }[result.state] ?? 'This code was refused. Start again on the device.';
    return showResult({ tone: 'danger', icon: ICONS.device, title: "This code can't be used", text, action: 'Enter another code', onAction: resetDevice });
  }
  if (result.kind === 'stepRequired') return notice(view, { title: 'This account has a step to finish first. Sign in with it normally once, then try again.' });
  if (result.kind === 'temporarilyUnavailable') return notice(view, { title: "We couldn't reach the sign-in service. Try again." });
  const messages = {
    invalidProof: 'Username or password is incorrect.',
    accountUnavailable: 'Username or password is incorrect.',
    attemptsExhausted: 'Too many attempts. Wait a few minutes and try again.',
    deviceSignInNotAllowed: "This account can't be used to sign in devices. An administrator can allow it.",
    passwordSignInDisabled: "Your account signs in with your organization's Microsoft account.",
    clientDenied: "This device can't be signed in here.",
    expired: 'This code has expired. Start again on the device.',
    expiredToken: 'This code has expired. Start again on the device.',
    accessDenied: 'This code was refused. Start again on the device.'
  };
  if (view !== 'deviceAccount' && (result.reason === 'invalidGrant' || result.reason === 'invalidRequest')) {
    return notice(view, { title: "We couldn't find that code. Check the code on the device and try again." });
  }
  if (['expired', 'expiredToken', 'accessDenied'].includes(result.reason)) {
    return showResult({ tone: 'danger', icon: ICONS.device, title: "This code can't be used", text: messages[result.reason], action: 'Enter another code', onAction: resetDevice });
  }
  if (view === 'deviceAccount') $('#device-account-form').password.value = '';
  notice(view, { title: messages[result.reason] ?? 'The request could not be completed. Please try again.' });
}

function resetDevice() {
  state.device = null;
  $('#device-form').reset();
  history.replaceState(null, '', pagePath('Identity/device'));
  show('deviceEntry', { back: true });
}

async function denyDevice(event) {
  clearNotices('deviceCheck');
  const result = await working(event.currentTarget, () => state.client.denyDevice(state.device.userCode));
  deviceAnswer(result, 'deviceCheck');
}

async function approveDevice(event) {
  event.preventDefault();
  const form = event.currentTarget;
  if (!form.username.value.trim()) return invalid(form.username, 'Enter the username.');
  if (!form.password.value) return invalid(form.password, 'Enter the password.');
  clearNotices('deviceAccount');
  const result = await working($('button.primary', form), () => state.client.approveDevice(state.device.userCode, {
    username: form.username.value, password: form.password.value
  }));
  deviceAnswer(result, 'deviceAccount');
}
