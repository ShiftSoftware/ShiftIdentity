import { create } from '../index.ts';
import { tokenDtoStore } from '../token-dto-store.ts';
import type { LinkPurpose, LoginClient, Provider } from '../types.ts';
import { returnFromWindow, windowAttempt } from '../window.ts';
import { AUTH_PAGES_MARKUP, SHIFT_LOGO } from './markup.ts';
import { applyLanguage, chooseLanguage, findSite, isLightColor, languages, loadConfig } from './settings.ts';
import type { Site } from './settings.ts';
import { forgetSecrets, goBack, listenToHistory, open, reopen, returnToFirst, showFirst, startAt } from './places.ts';
import { resetState, state } from './state.ts';
import type { PageConfig, ResultScreen } from './state.ts';
import { AUTH_PAGES_CSS } from './styles.ts';
import { fillResult, refreshText } from './texts.ts';
import { $, $$, clearInvalid, clearNotices, closeErrors, closeLanguageMenu, closeNotice, drawCode, easeHeight, formOf, invalid, notice, part, setText, show, t, translateStatic, working } from './ui.ts';

export type { PageConfig };

export interface AuthPagesOptions {
  config?: string | PageConfig;
  root?: ParentNode;
  client?: LoginClient;
  screen?: string;
  returnUrl?: string;
  onSignedIn?: (returnUrl: string) => void;
}

const DEVICE_LETTERS = /^[BCDFGHJKLMNPQRSTVWXZ]{8}$/;
const ROUTES: Record<string, string> = {
  'identity/login': 'login',
  'identity/auth/authcode': 'authCode',
  'identity/device': 'device',
  'identity/resetpassword': 'resetLink',
  'identity/verifyemail': 'verifyLink',
  'identity/sendresetpasswordlink': 'requestReset',
  'identity/sendemailverificationlink': 'requestVerification'
};
const PASSWORD_FAILURES: Record<string, string> = {
  tooShort: 'The password must be at least 15 characters long',
  tooLong: 'The password must not be longer than 128 characters',
  invalidText: 'The password contains characters that are not allowed',
  blocked: 'This password is too common or based on the username',
  sameAsCurrent: 'New Password can not be the same as the current password'
};
const PASSWORD_RULES = 'Use 15–128 characters. Spaces and Unicode are allowed. Choose a different password that is not common or based on your username.';
const UNREACHABLE = "We couldn't reach the sign-in service.";
const CHECK_CONNECTION = 'Check your connection and try again in a moment.';
const SESSION_EXPIRED = 'Your session has expired. Please log in again.';
const TOO_MANY = 'Too many attempts. Wait a few minutes and try again.';
const WINDOW_NOT_NEEDED = 'This sign-in window is no longer needed. You can close it.';
const NOT_COMPLETED = 'The request could not be completed. Please try again.';
const NOT_ACCEPTED = 'That password or code was not accepted. Try again.';
const CODE_NOT_COMPLETE = 'That code is not complete. Enter the 8 letters shown on the device.';

let site: Site = { api: '' };
// A full code is sent by itself. A press on the button that comes just after its refusal belongs to that code.
let codeRefused = -Infinity;
let restoreIcon: (() => void) | null = null;
let restoreMargin: (() => void) | null = null;

const APP_ROUTES = ['login', 'device', 'requestReset', 'requestVerification'];

export async function mountAuthPages(options: AuthPagesOptions = {}): Promise<() => void> {
  resetState();
  const controller = new AbortController();
  state.signal = controller.signal;
  state.app = !!options.client;
  state.root = options.root ?? document;
  state.query = new URLSearchParams(location.search);
  state.returnUrl = options.returnUrl ?? '';
  state.onSignedIn = options.onSignedIn ?? null;
  const drawn = part('card') ? null : draw(state.root);
  state.host = drawn ?? (state.app && state.root instanceof HTMLElement ? state.root : document.documentElement);

  const unmount = () => {
    // A host's own markup stays in the page.
    forgetSecrets();
    controller.abort();
    drawn?.remove();
    restoreIcon?.();
    restoreIcon = null;
    restoreMargin?.();
    restoreMargin = null;
    if (!options.client) state.client?.dispose();
    resetState();
  };
  try {
    await boot(options);
  } catch (error) {
    console.error(error);
    showResult({ tone: 'danger', title: UNREACHABLE, text: CHECK_CONNECTION, action: 'Retry', onAction: () => location.reload() });
  }
  return unmount;
}

function draw(root: ParentNode): HTMLElement {
  const host = document.createElement('div');
  host.className = 'login-js-auth';
  const style = document.createElement('style');
  style.textContent = AUTH_PAGES_CSS;
  host.innerHTML = AUTH_PAGES_MARKUP;
  host.prepend(style);
  (root === document ? document.body : root).append(host);
  // The browser's own margin would put a white edge around the page, and a scroll bar beside it.
  if (root === document) {
    const { style: page } = document.body;
    const before = page.margin;
    page.margin = '0';
    restoreMargin = () => { page.margin = before; };
  }
  state.root = host;
  return host;
}

async function boot(options: AuthPagesOptions) {
  state.route = state.app ? APP_ROUTES.find((route) => route === options.screen) ?? 'login' : readRoute();
  const config = options.config ?? (state.app ? {} : '/identity-auth.json');
  state.config = typeof config === 'string' ? await loadConfig(config) : config;
  applyBranding();
  const [found] = await Promise.all([
    state.app ? { api: '', helpGuideUrl: state.config.helpGuideUrl } : findSite(state.config),
    // The language of a link from an email stays for the pages that come after it.
    applyLanguage(chooseLanguage(), !state.app && state.query.has('lang'))
  ]);
  site = found;
  showLanguages();
  wire();
  translate();

  state.client = options.client ?? create({
    identityUrl: site.api.replace(/\/api\/?$/, ''),
    pageUrl: location.origin,
    language: state.language?.culture,
    sessionStore: tokenDtoStore({ cookieDomain: site.cookieDomain }),
    refresh: { beforeExpiry: false },
    navigate: (url) => location.assign(url)
  });

  const start: Record<string, () => unknown> = {
    login: startLogin,
    authCode: () => startAuthCode(),
    device: startDevice,
    resetLink: () => startLink('reset'),
    verifyLink: () => startLink('verify'),
    requestReset: () => startAt('reset'),
    requestVerification: () => startAt('verification')
  };
  await start[state.route]();
}

function readRoute() {
  const path = (state.query.get('screen') ?? location.pathname).replace(/^\/+|\/+$/g, '').toLowerCase();
  const match = Object.keys(ROUTES).find((route) => path === route || path.startsWith(route + '/'));
  return match ? ROUTES[match] : 'login';
}

function translate() {
  translateStatic();
  setText('languageLabel', state.language?.label ?? '');
  for (const option of $$('[data-part="languageMenu"] [data-culture]')) {
    option.setAttribute('aria-selected', String(option.dataset.culture === state.language?.culture));
  }
  if (!state.app) document.title = t(state.config.title || state.config.organization || 'Login');
  refreshText();
}

function applyBranding() {
  const { title, logo, icon, primaryColor, footnote } = state.config;
  const organization = [state.config.organization, title].find((name) => typeof name === 'string' && name) ?? '';
  if (typeof primaryColor === 'string' && /^#[0-9a-f]{3,8}$/i.test(primaryColor)) {
    state.host.style.setProperty('--primary', primaryColor);
  }
  state.host.classList.toggle('light-primary', isLightColor(getComputedStyle(state.host).getPropertyValue('--primary')));
  // The markup has no logo of its own: the browser would show it until the host's logo has loaded.
  const image = part<HTMLImageElement>('logo');
  if (image) {
    const own = typeof logo === 'string' && logo;
    image.src = own || SHIFT_LOGO;
    image.alt = own ? organization : '';
    image.classList.toggle('shift', !own);
  }
  if (organization || logo) setText('brandName', organization);
  if (typeof icon === 'string' && icon) restoreIcon = setIcon(icon);
  if (typeof footnote === 'string') setText('footnote', footnote);
}

function showLanguages() {
  const list = languages();
  const menu = part('languageMenu');
  if (list.length < 2 || !menu || !part('language')) return;
  part('language').hidden = false;
  menu.replaceChildren(...list.map((language) => {
    const item = document.createElement('li');
    item.setAttribute('role', 'presentation');
    const button = document.createElement('button');
    button.type = 'button';
    button.setAttribute('role', 'option');
    button.dataset.culture = language.culture;
    button.lang = language.culture;
    button.textContent = language.label;
    button.addEventListener('click', async () => {
      closeLanguageMenu();
      await applyLanguage(language, true);
      easeHeight(translate);
    }, listening());
    item.append(button);
    return item;
  }));
}

function setIcon(address: string): () => void {
  const before = [...document.querySelectorAll('link[rel~="icon"]')];
  const link = document.createElement('link');
  link.rel = 'icon';
  link.href = address;
  for (const other of before) other.remove();
  document.head.append(link);
  return () => {
    link.remove();
    document.head.append(...before);
  };
}

const listening = () => ({ signal: state.signal });

function on(action: string, listener: (event: Event) => unknown) {
  for (const element of $$(`[data-action="${action}"]`)) element.addEventListener('click', listener, listening());
}

function submit(form: string, listener: (form: HTMLFormElement, event: SubmitEvent) => unknown) {
  formOf(form)?.addEventListener('submit', (event) => {
    event.preventDefault();
    const target = event.currentTarget as HTMLFormElement;
    if (target.classList.contains('working') || (target.code?.value === '' && performance.now() - codeRefused < 1000)) return;
    closeErrors(target.closest<HTMLElement>('[data-screen]')!);
    listener(target, event);
  }, listening());
}

const primaryOf = (form: HTMLFormElement) => $('button[type="submit"], button.primary', form);

function wire() {
  part('languageButton')?.addEventListener('click', (event) => {
    event.stopPropagation();
    const open = part('language')?.classList.toggle('open') ?? false;
    part('languageButton').setAttribute('aria-expanded', String(open));
    if (open) $('[data-part="languageMenu"] [aria-selected="true"]')?.focus();
  }, listening());
  document.addEventListener('click', (event) => {
    if (!part('language')?.contains(event.target as Node)) closeLanguageMenu();
  }, listening());
  document.addEventListener('keydown', (event) => {
    if (event.key === 'Escape') closeLanguageMenu();
  }, listening());

  part('languageMenu')?.addEventListener('keydown', (event) => {
    const options = $$('[role="option"]', part('languageMenu'));
    const at = options.indexOf(document.activeElement as HTMLElement);
    const next = { ArrowDown: at + 1, ArrowUp: at - 1, Home: 0, End: -1 }[event.key];
    if (next === undefined) return;
    event.preventDefault();
    options.at(next % options.length)?.focus();
  }, listening());

  state.root.addEventListener('click', (event) => {
    const pressed = (event.target as Element).closest<HTMLElement>('[data-part="noticeClose"], [data-part="noticeHelp"]');
    if (pressed?.dataset.part === 'noticeClose') closeNotice(pressed.closest<HTMLElement>('[data-part="noticeRegion"]')!, true);
    if (pressed?.dataset.part === 'noticeHelp') open('access');
  }, listening());

  // The name of a field is its label alone. Without this, the button inside the label is read as a part of it.
  for (const label of $$('.field > span:first-child')) {
    label.id ||= 'label-' + Math.random().toString(36).slice(2);
    $('input', label.parentElement!)?.setAttribute('aria-labelledby', label.id);
  }

  for (const button of $$('[data-reveal]')) {
    button.setAttribute('aria-pressed', 'false');
    button.addEventListener('click', () => {
      const input = $<HTMLInputElement>('input', button.parentElement!);
      input.type = input.type === 'password' ? 'text' : 'password';
      button.setAttribute('aria-pressed', String(input.type === 'text'));
      translateStatic(button.parentElement!);
    }, listening());
  }

  for (const button of $$('[data-go]')) button.addEventListener('click', () => button.dataset.go === 'signIn' ? toLogin() : open(button.dataset.go!), listening());
  part('back')?.addEventListener('click', () => state.trail.length ? goBack() : toLogin(), listening());
  on('toLogin', toLogin);
  if (!state.app) {
    listenToHistory({ device: placeOfDevice });
    // A newer link from an email that opens in this tab changes only the part after the #, so the page does not load again.
    const kind = ({ resetLink: 'reset', verifyLink: 'verify' } as const)[state.route];
    if (kind) addEventListener('hashchange', () => {
      if (/(^#|&)grant=/.test(location.hash)) startLink(kind);
    }, listening());
    // The browser can bring this page back as it was left: "Signing in…", for ever.
    addEventListener('pageshow', (event) => {
      if (event.persisted && state.view === 'working') location.reload();
    }, listening());
  }

  for (const input of $$<HTMLInputElement>('input[data-code="digits"]')) {
    drawCode(input);
    const caretToEnd = () => {
      if (input.selectionStart === input.selectionEnd) input.setSelectionRange(input.value.length, input.value.length);
    };
    for (const event of ['focus', 'click', 'keyup']) input.addEventListener(event, caretToEnd, listening());
    input.addEventListener('input', () => {
      const digits = latinDigits(input.value).replace(/\D/g, '');
      const sent = input.dataset.sent ?? '';
      delete input.dataset.sent;
      input.value = (digits.length > sent.length && digits.startsWith(sent) ? digits.slice(sent.length) : digits).slice(0, 8);
      drawCode(input);
      if (input.value.length === 6 && input.form && !input.form.classList.contains('working')) input.form.requestSubmit();
    }, listening());
  }
  for (const button of $$('[data-paste]')) {
    button.hidden = !navigator.clipboard?.readText;
    button.addEventListener('click', () => pasteCode($<HTMLInputElement>('input', button.parentElement!)), listening());
  }
  for (const input of $$<HTMLInputElement>('input[data-code="device"]')) {
    input.addEventListener('input', () => {
      input.value = groupLetters(deviceLetters(input.value).slice(0, 8));
    }, listening());
  }
  formOf('newPassword')?.password.addEventListener('input', (event: Event) => {
    const value = (event.target as HTMLInputElement).value;
    const length = [...value].length;
    const level = length === 0 ? 0 : length < 15 ? 1 : length < 20 ? 2 : new Set(value).size > 8 ? 4 : 3;
    const strength = part('strength');
    if (strength) strength.dataset.level = String(level);
  }, listening());
  on('copyKey', async (event) => {
    const button = event.currentTarget as HTMLElement;
    try {
      await navigator.clipboard.writeText(part('setupKey')?.dataset.key ?? '');
      button.classList.add('copied');
      setTimeout(() => button.classList.remove('copied'), 1600);
    } catch {}
  });
  for (const input of $$<HTMLInputElement>('input')) input.addEventListener('input', () => clearInvalid(input), listening());

  submit('signIn', submitSignIn);
  submit('mfa', (form) => submitCode(form, 'mfa', (code) => state.client.completeMfa(code)));
  submit('enroll', (form) => submitCode(form, 'enroll', (code) => state.client.confirmAuthenticator(code)));
  submit('password', submitPassword);
  submit('newPassword', submitNewPassword);
  submit('recovery', submitRecovery);
  submit('email', submitEmailRequest);
  submit('device', submitDeviceCode);
  submit('deviceAccount', approveDevice);
  for (const button of $$('[data-provider]')) button.addEventListener('click', () => startProvider(button), listening());
  on('sendVerification', sendVerificationFromStep);
  on('allow', allowApp);
  on('deny', () => {
    if (windowAttempt(appRequest().returnUrl) !== null) close();
    location.assign('/');
  });
  on('switchAccount', switchAccount);
  on('verifyEmail', submitEmailVerification);
  on('deviceContinue', () => open('deviceAccount'));
  on('cancelSetup', toLogin);
  on('deviceDeny', denyDevice);
  on('result', () => {
    const result = state.result;
    state.result = null;
    result?.onAction();
  });
}

async function pasteCode(input: HTMLInputElement) {
  const text = await navigator.clipboard.readText().catch(() => '');
  const code = /(?<!\d)\d{3,4}[\s-]?\d{3,4}(?!\d)/.exec(latinDigits(text))?.[0].replace(/\D/g, '');
  if (!code) return invalid(input, "We couldn't paste a 6-digit code. Enter it by hand.");
  input.value = code;
  input.dispatchEvent(new Event('input', { bubbles: true }));
  if (code.length > 6) input.form?.requestSubmit();
}

function resetCode(name: string) {
  const form = formOf(name);
  if (!form) return;
  form.reset();
  delete form.code.dataset.sent;
  drawCode(form.code);
}

// The sign-in form. The pages of an email link and of an email request are not the sign-in page, so they go to it.
function toLogin(): unknown {
  if (state.home === 'signIn') return showFirst();
  if (!state.app) return location.assign(pagePath('Identity/login', 'securityLink=cancelled'));
  startAt('signIn', { back: true });
  return loadProviders();
}

// Only the host's own answer names this address. Anything but a plain web address is not followed.
function webAddress(value: string | null): string | null {
  try {
    const address = new URL(value ?? '');
    return ['http:', 'https:'].includes(address.protocol) && !address.username && !address.password ? address.href : null;
  } catch {
    return null;
  }
}

function unavailableNotice(screen: string, result: any, reference = 'LOGIN-SERVICE') {
  notice(screen, { title: UNREACHABLE, text: CHECK_CONNECTION, reference: result?.status ? reference + '-' + result.status : reference });
}

const returnPath = () => localReturnPath(state.providerReturnUrl || (state.app ? state.returnUrl : queryValue('ReturnUrl', 'returnUrl')));

function finishSignIn(replace = false) {
  const target = returnPath();
  if (state.onSignedIn) return state.onSignedIn(target);
  showWorking('Signing in…');
  const attempt = windowAttempt(target);
  if (attempt !== null) {
    return void returnFromWindow(attempt).then((received) => {
      if (!received) showResult({ tone: 'success', title: WINDOW_NOT_NEEDED, text: '', action: 'Close', onAction: () => close() });
    });
  }
  // A step is an entry of its own in the browser's history. Back from the app would stop at it, so the app replaces it.
  if (replace || state.trail.length) location.replace(target);
  else location.assign(target);
}

function localReturnPath(value: string | null | undefined) {
  if (typeof value !== 'string' || !value) return '/';
  const path = value.trim().replace(/^\/+/, '');
  if (/^[a-z][a-z0-9+.-]*:/i.test(path) || path.includes('\\') || value.trim().startsWith('//') || /[\u0000-\u001f]/.test(path)) return '/';
  return '/' + path;
}

function pagePath(route: string, query = '') {
  const here = location.pathname.replace(/\/+$/, '').toLowerCase();
  if (Object.keys(ROUTES).some((known) => here === '/' + known || here.startsWith('/' + known + '/'))) return '/' + route + (query ? '?' + query : '');
  const params = new URLSearchParams(query);
  params.set('screen', route);
  return location.pathname + '?' + params;
}

// An Arabic keyboard types ٠ to ٩, and a Persian one ۰ to ۹.
const latinDigits = (text: string) => text.replace(/[٠-٩۰-۹]/g, (digit) => String(digit.charCodeAt(0) & 15));
const queryValue = (...names: string[]) => names.map((name) => state.query.get(name)).find((value) => value !== null) ?? null;

function showWorking(title: string) {
  show('working');
  setText('workingTitle', t(title));
}

function showResult(result: ResultScreen) {
  forgetSecrets();
  state.result = result;
  fillResult(result);
  show('result');
}

async function startLogin() {
  const providerReturn = /(^#|&)(microsoft|google)(-error)?=/.test(location.hash);
  const link = state.query.get('securityLink');

  if (state.app && state.query.get('AuthCode')) return catchPageReturn();

  // Sent here by the page of an email link. The open session can be another user's, so the form and its message come first.
  if (!providerReturn && !link && state.client.getUser()) {
    const token = await state.client.getToken();
    if (token.kind === 'tokenAvailable') return finishSignIn(true);
  }

  if (providerReturn) return catchProviderReturn();

  if (reopen()) return loadProviders();
  await showSignIn();
  if (link === 'reset') notice('signIn', { text: 'Password reset. Sign in with your new password.', tone: 'success', slot: 'info' });
  if (link === 'verification') notice('signIn', { text: 'Your email is verified. You can now sign in.', tone: 'success', slot: 'info' });
}

async function catchProviderReturn() {
  const refused = /-error=/.test(location.hash);
  if (!refused) showWorking('Signing in…');
  const [result] = await Promise.all([state.client.handleProviderReturn(), refused ? showSignIn() : loadProviders()]);
  history.replaceState(history.state, '', location.pathname + location.search);
  if (!result) return startAt('signIn', { back: true });
  state.providerReturnUrl = result.returnUrl;
  await afterSignInAttempt(result, result.provider);
}

async function loadProviders() {
  const offered = await state.client.getProviders();
  const { microsoft, google } = state.config.providers ?? {};
  state.providers = { ...offered, microsoft: offered.microsoft && microsoft === true, google: offered.google && google === true };
  for (const button of $$('[data-provider]')) button.hidden = !state.providers[button.dataset.provider as Provider];
  part('providers')?.classList.toggle('open', state.providers.microsoft || state.providers.google);
}

async function showSignIn() {
  const providers = loadProviders();
  if (state.home === 'signIn') showFirst();
  else startAt('signIn');
  await providers;
}

async function submitSignIn(form: HTMLFormElement) {
  const username = form.username.value.trim();
  const password = form.password.value;
  if (!username) return invalid(form.username, 'Enter the username.');
  if (!password) return invalid(form.password, 'Enter the password.');
  state.username = username;
  clearNotices('signIn');

  const domain = username.includes('@') ? username.slice(username.lastIndexOf('@') + 1).toLowerCase() : '';
  const microsoftOnly = !!domain && state.providers.microsoftDomains.some((item) => item.toLowerCase() === domain);
  const result: any = await working(primaryOf(form), async () => microsoftOnly
    ? { kind: 'refused', reason: 'passwordSignInDisabled' }
    : state.client.signIn({ username, password }));
  await afterSignInAttempt(result);
}

async function afterSignInAttempt(result: any, provider: string | null = null): Promise<unknown> {
  state.provider = provider;
  switch (result.kind) {
    case 'signedIn':
      return signedIn();
    case 'mfaRequired':
      resetCode('mfa');
      return open('mfa');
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

function signInFailure(result: any) {
  const provider = state.provider;
  const reason: string = result.kind === 'temporarilyUnavailable' ? 'unavailable' : result.reason;
  const passwords = ['invalidProof', 'accountUnavailable'];
  const message = ({
    unavailable: UNREACHABLE,
    passwordSignInDisabled: "Your account signs in with your organization's Microsoft account.",
    providerNotAllowedForAccount: "Your account signs in with your organization's Microsoft account.",
    providerAccountNotFound: provider === 'google' ? "No account uses this Google account's email." : "No account uses this Microsoft account's email.",
    providerEmailUnverified: provider === 'google' ? "Google can't confirm this account's email." : "Microsoft didn't confirm this account's email."
  } as Record<string, string>)[reason] ?? (reason === 'accountUnavailable' && provider ? "This account can't sign in."
    : provider ? (provider === 'google' ? "Google sign-in didn't complete." : "Microsoft sign-in didn't complete.")
      : passwords.includes(reason) ? 'Username or password is incorrect.'
        : reason === 'attemptsExhausted' ? TOO_MANY
          : "We couldn't sign you in.");
  const hint = ({
    unavailable: CHECK_CONNECTION,
    passwordSignInDisabled: state.providers.microsoft ? 'Choose Sign in with Microsoft. Your account has no password here.' : "This app doesn't offer Microsoft sign-in yet, so your account can't sign in here.",
    providerNotAllowedForAccount: "Choose Sign in with Microsoft and use your organization's account, not a personal or other account.",
    providerAccountNotFound: 'Sign in with your username and password, or ask your administrator to put this email on your account.',
    providerEmailUnverified: 'Sign in with your username and password instead.'
  } as Record<string, string>)[reason] ?? (reason === 'accountUnavailable' && provider ? 'Contact your administrator.'
    : provider ? 'Try again. If the problem continues, share this error reference with your administrator.'
      : reason === 'attemptsExhausted' ? ''
        : passwords.includes(reason) ? 'Try again, or get help accessing your account.'
        : 'Try again in a moment. If the problem continues, share this error reference with your administrator.');
  const reference = reason === 'unavailable' ? 'LOGIN-SERVICE' : provider ? provider.toUpperCase() + '-' + reason.toUpperCase() : 'LOGIN-REFUSED';
  const guide = site.helpGuideUrl ? { text: 'Read the sign-in guide', href: site.helpGuideUrl } : null;
  notice('signIn', { title: message, text: hint, reference, link: guide, help: true });
  if (!provider && passwords.includes(reason) && matchMedia('(pointer: fine)').matches) formOf('signIn')?.password.focus();
}

function resetNewPassword() {
  const form = formOf('newPassword');
  form?.reset();
  const strength = part('strength');
  if (strength) strength.dataset.level = '0';
  return form;
}

function stepRequired(result: any) {
  const purposeText: Record<string, string> = {
    passwordChange: 'Additional account verification is required before the password can be changed.',
    mfaEnrollment: 'Additional account verification is required before the authenticator can be changed.',
    mfaReplacement: 'Additional account verification is required before the authenticator can be changed.'
  };
  if (result.step === 'passwordChange' && result.canContinue) {
    state.link = null;
    refreshText();
    const form = resetNewPassword();
    if (form?.username) form.username.value = state.username;
    open('newPassword');
  } else if (result.step === 'password' && result.canContinue) {
    state.passwordMode = result.purpose === 'mfaEnrollment' ? 'enroll' : 'change';
    refreshText();
    formOf('password')?.reset();
    open('password');
  } else if (result.step === 'mfaEnrollment' && result.canContinue && result.authenticator) {
    const svg = result.authenticator.svg;
    const picture = part('qr');
    if (picture) picture.innerHTML = svg.includes('<svg') ? svg.slice(svg.indexOf('<svg')) : '';
    const key = result.authenticator.secret.replace(/\s/g, '');
    const setupKey = part('setupKey');
    if (setupKey) {
      setupKey.dataset.key = key;
      setupKey.textContent = key.replace(/(.{4})/g, '$1 ').trim();
    }
    resetCode('enroll');
    open('enroll');
    if (result.purpose === 'mfaRecovery' || result.purpose === 'login') {
      notice('enroll', { text: 'You must set up two-factor authentication to continue', tone: 'info' });
    }
  } else if (result.step === 'emailVerification') {
    open('verifyStep');
  } else if (result.step === 'mfaRecovery') {
    open('recovery');
    notice('recovery', { text: 'Authenticator recovery is required', tone: 'info' });
  } else {
    showResult({
      tone: 'danger',
      title: 'Additional authentication required',
      text: purposeText[result.purpose] ?? 'Additional account verification is required before signing in.',
      action: 'Back to login',
      onAction: toLogin
    });
  }
  if (state.view === 'result' || !state.view) return;
  if (result.passwordChanged) {
    notice(state.view, { text: 'Password changed. Additional account verification is required before signing in.', tone: 'success' });
  } else if (result.authenticatorChanged) {
    notice(state.view, { text: 'Authenticator updated. Additional account verification is required before signing in.', tone: 'success' });
  }
}

async function signedIn() {
  forgetSecrets();
  if (state.route === 'authCode') {
    state.finished = true;
    returnToFirst();
    return issueAppCode();
  }
  finishSignIn();
}

async function submitCode(form: HTMLFormElement, screen: string, send: (code: string) => Promise<unknown>) {
  drawCode(form.code);
  const code = latinDigits(form.code.value.trim());
  if (!/^\d{6,8}$/.test(code)) return invalid(form.code, 'Enter the code the app shows, using digits only.');
  clearNotices(screen);
  const result = await working(primaryOf(form), () => send(code));
  stepFailureOr(screen, result, () => {
    notice(screen, { title: NOT_ACCEPTED });
    resetCode(screen);
    codeRefused = performance.now();
    form.code.focus();
  });
  // The person can send the same code again. The first digit of a new one takes its place.
  if ((result as any).kind === 'temporarilyUnavailable') form.code.dataset.sent = code;
}

async function submitPassword(form: HTMLFormElement) {
  if (!form.password.value) return invalid(form.password, 'Enter the password.');
  clearNotices('password');
  const result = await working(primaryOf(form), () => state.client.confirmPassword(form.password.value));
  stepFailureOr('password', result, () => {
    notice('password', { title: NOT_ACCEPTED });
    form.password.focus();
  });
}

async function submitNewPassword(form: HTMLFormElement) {
  const password = form.password.value;
  if (!password) return invalid(form.password, 'Enter the password.');
  if (password !== form.confirm.value) return invalid(form.confirm, 'Passwords must match.');
  clearNotices('newPassword');
  const link = state.link;
  if (link) {
    const result: any = await working(primaryOf(form), () => state.client.completePasswordReset(link.handle, password));
    if (result.kind === 'passwordReset') {
      state.link = null;
      history.replaceState(null, '', pagePath('Identity/login', 'securityLink=reset'));
      state.route = 'login';
      state.query = new URLSearchParams('securityLink=reset');
      await showSignIn();
      return notice('signIn', { text: 'Password reset. Sign in with your new password.', tone: 'success', slot: 'info' });
    }
    return newPasswordFailure(result, () => linkFailure(result, 'The change could not be confirmed. The link may have expired or been replaced. Request a new link; if you just reset your password, try signing in with the new password first.'));
  }
  const result = await working(primaryOf(form), () => state.client.changePassword(password));
  stepFailureOr('newPassword', result, () => {});
}

function newPasswordFailure(result: any, otherwise: () => void) {
  if (result.kind === 'refused' && result.reason === 'invalidNewPassword') {
    notice('newPassword', {
      title: PASSWORD_FAILURES[result.passwordFailure] ?? 'Choose a password that meets the password requirements and try again.',
      // The rules stand above the fields already. A markup of its own can be without them.
      text: formOf('newPassword')?.closest('[data-screen]')?.querySelector('.hint') ? '' : PASSWORD_RULES
    });
    const input = formOf('newPassword')?.password;
    if (input) invalid(input, '');
    return;
  }
  if (result.kind === 'temporarilyUnavailable') return unavailableNotice('newPassword', result);
  otherwise();
}

function stepFailureOr(screen: string, result: any, onWrongCode: () => void) {
  if (['signedIn', 'mfaRequired', 'stepRequired', 'returnToLogin'].includes(result.kind)) return afterSignInAttempt(result, state.provider);
  if (result.kind === 'temporarilyUnavailable') return unavailableNotice(screen, result);
  if (result.reason === 'invalidProof') return onWrongCode();
  if (result.reason === 'invalidNewPassword') return newPasswordFailure(result, () => {});
  const text = result.reason === 'attemptsExhausted' ? TOO_MANY
    : result.reason === 'expired' || result.reason === 'noPendingSignIn' ? SESSION_EXPIRED
      : 'Sign-in could not be completed. Try again.';
  showResult({ tone: 'danger', title: "We couldn't sign you in.", text, action: 'Back to login', onAction: toLogin });
}

async function submitRecovery(form: HTMLFormElement) {
  for (const name of ['username', 'password', 'code']) {
    if (!form[name].value.trim()) return invalid(form[name]);
  }
  clearNotices('recovery');
  state.username = form.username.value.trim();
  const result: any = await working(primaryOf(form), () => state.client.recoverAuthenticator({
    username: form.username.value, password: form.password.value, recoveryCode: form.code.value
  }));
  if (result.kind === 'temporarilyUnavailable') return unavailableNotice('recovery', result);
  if (result.kind === 'refused') {
    return notice('recovery', {
      title: result.reason === 'attemptsExhausted' ? TOO_MANY : 'Recovery could not be verified. Check your password and recovery code, or ask the administrator for a new code.'
    });
  }
  await afterSignInAttempt(result);
}

// The language on the page now: the person can have changed it after the client was made.
const emailLanguage = () => ({ language: state.language?.culture });

async function submitEmailRequest(form: HTMLFormElement) {
  const identifier = form.identifier.value.trim();
  if (!identifier) return invalid(form.identifier, 'Enter your username or saved email address.');
  clearNotices('reset');
  const send = state.emailMode === 'verify' ? state.client.requestEmailVerification : state.client.requestPasswordReset;
  emailResult('reset', await working(primaryOf(form), () => send(identifier, emailLanguage())));
}

async function sendVerificationFromStep(event: Event) {
  // After Microsoft or Google the page does not know the name of the account, so the person types it.
  if (!state.username) return open('verification');
  state.emailMode = 'verify';
  refreshText();
  clearNotices('verifyStep');
  const result = await working(event.currentTarget as HTMLElement, () => state.client.requestEmailVerification(state.username, emailLanguage()));
  emailResult('verifyStep', result);
}

function emailResult(screen: string, result: any) {
  if (result.kind === 'emailRequested') return show('sent');
  if (result.kind === 'temporarilyUnavailable') return notice(screen, { title: 'Email requests are unavailable right now. Please wait and try again.' });
  notice(screen, { title: result.reason === 'attemptsExhausted' ? TOO_MANY : NOT_COMPLETED });
}

async function catchPageReturn() {
  showWorking('Signing in…');
  const result = await state.client.handleRedirect();
  if (result.kind === 'signedIn') {
    state.providerReturnUrl = result.returnUrl;
    return finishSignIn(true);
  }
  await showSignIn();
  notice('signIn', { title: NOT_COMPLETED });
}

async function startProvider(button: HTMLElement) {
  clearNotices('signIn');
  const provider = button.dataset.provider as Provider;
  const returnUrl = state.route === 'authCode' ? location.pathname.replace(/^\/+/, '') + location.search : queryValue('ReturnUrl', 'returnUrl') ?? '';
  await working(button, async () => {
    const result = state.app
      ? await state.client.signInWithPage({ returnUrl: localReturnPath(state.returnUrl) })
      : await state.client.signInWithProvider(provider, { returnUrl });
    if (!result || result.kind === 'redirecting') return cameBack();
    state.provider = provider;
    signInFailure(result);
  });
}

// The browser can bring back a page that has left as it was, with its buttons still disabled.
const cameBack = () => new Promise<void>((resolve) => addEventListener('pageshow', () => resolve(), { once: true, ...listening() }));

function appRequest() {
  return {
    appId: queryValue('AppId', 'appId') ?? '',
    codeChallenge: queryValue('CodeChallenge', 'codeChallenge') ?? '',
    returnUrl: queryValue('ReturnUrl', 'returnUrl') ?? ''
  };
}

async function startAuthCode({ again = false } = {}) {
  endSessionOnRequest();
  const request = appRequest();
  if (!request.appId || !request.codeChallenge) {
    return showResult({ tone: 'danger', title: "We couldn't sign you in.", text: NOT_COMPLETED, action: 'Go to login', onAction: () => location.assign(pagePath('Identity/login')) });
  }
  if (!state.client.getUser()) return !again && reopen() ? loadProviders() : showSignIn();
  showWorking('Signing in…');
  const renewed = await state.client.getToken({ renew: true });
  if (renewed.kind === 'signInRequired') return sessionExpired();
  return issueAppCode();
}

// The user signed out of the app that opened this page. Taken out of the address first: a reload, or the return from
// Microsoft or Google, must not sign out the next user.
function endSessionOnRequest() {
  if ((queryValue('SignOut', 'signOut') ?? '').toLowerCase() !== 'true') return;
  const address = new URL(location.href);
  for (const name of ['SignOut', 'signOut']) {
    address.searchParams.delete(name);
    state.query.delete(name);
  }
  history.replaceState(history.state, '', address);
  void state.client.signOut();
}

async function sessionExpired() {
  await showSignIn();
  notice('signIn', { text: SESSION_EXPIRED, tone: 'info', slot: 'info' });
}

async function issueAppCode() {
  state.finished = true;
  showWorking('Signing in…');
  state.appCodeUser = state.client.getUser()?.id;
  const result = await state.client.createAppCode(appRequest());
  if (result.kind === 'appCode') {
    state.appCode = result;
    if ((state.query.get('NoNeedAuthCode') ?? '').toLowerCase() === 'true') {
      const base = result.redirectUri.replace(/\/+$/, '');
      return location.assign(result.returnUrl ? base + '/' + result.returnUrl.replace(/^\/+/, '') : result.redirectUri);
    }
    refreshText();
    return show('consent');
  }
  if (result.kind === 'temporarilyUnavailable') {
    return showResult({ tone: 'danger', title: UNREACHABLE, text: CHECK_CONNECTION, action: 'Retry', onAction: () => location.reload() });
  }
  if (result.kind === 'signInRequired') return sessionExpired();
  const serverMessage = result.serverMessage;
  showResult({ tone: 'danger', title: "We couldn't sign you in.", text: serverMessage || NOT_COMPLETED, raw: !!serverMessage, action: 'Retry', onAction: () => location.reload() });
}

async function allowApp(event: Event) {
  await working(event.currentTarget as HTMLElement, async () => {
    // The code belongs to the user who was signed in when the page opened. Another tab may have signed out since.
    const token = await state.client.getToken();
    if (token.kind === 'signInRequired' || state.client.getUser()?.id !== state.appCodeUser) return startAuthCode({ again: true });
    location.assign(state.appCode!.callbackUrl);
    await cameBack();
  });
}

async function switchAccount() {
  void state.client.signOut();
  state.appCode = null;
  formOf('signIn')?.reset();
  await showSignIn();
}

async function startLink(kind: 'reset' | 'verify') {
  startAt('link', { hidden: true });
  const fragment = new URLSearchParams(location.hash.slice(1));
  const grant = fragment.get('grant');
  const purpose = fragment.get('purpose') ?? '';
  history.replaceState(history.state, '', location.pathname + location.search);
  const purposes: Record<string, LinkPurpose> = kind === 'verify'
    ? { EmailVerify: 'emailVerify' }
    : { PasswordResetEmail: 'passwordResetEmail', PasswordResetManual: 'passwordResetManual' };
  if (!grant || !purposes[purpose]) return linkFailure({ kind: 'refused', reason: 'invalidGrant' }, LINK_ENDED, kind);
  return openLink({ grant, purpose: purposes[purpose] }, kind);
}

/** The answer, unless the person has left the screen that waits for it. */
async function unlessLeft<T>(answer: Promise<T>): Promise<T> {
  const { left, signal } = state;
  const result = await answer;
  return left === state.left && !signal.aborted ? result : new Promise<T>(() => {});
}

async function openLink(link: { grant: string; purpose: LinkPurpose }, kind: 'reset' | 'verify'): Promise<unknown> {
  showWorking('Checking your link…');
  const result = await unlessLeft(state.client.openSecurityLink(link));
  if (result.kind === 'temporarilyUnavailable') {
    // The secret of the link is no longer in the address, so a reload could not open it.
    return showResult({ tone: 'danger', title: UNREACHABLE, text: CHECK_CONNECTION, action: 'Retry', onAction: () => openLink(link, kind) });
  }
  if (result.kind !== 'linkOpened') return linkFailure(result, LINK_ENDED, kind);
  state.link = result;
  refreshText();
  if (kind === 'verify') return show('linkVerify');
  resetNewPassword();
  show('newPassword');
}

const LINK_ENDED = 'This link is invalid, expired or has been replaced. Request a new link.';

function linkFailure(result: any, text = LINK_ENDED, kind: 'reset' | 'verify' = 'reset') {
  state.link = null;
  showResult({
    tone: 'danger',
    title: "This link can't be used",
    text,
    action: 'Request a new link',
    onAction: () => startAt(kind === 'verify' ? 'verification' : 'reset')
  });
}

async function submitEmailVerification(event: Event) {
  clearNotices('linkVerify');
  const handle = state.link?.handle ?? '';
  const result: any = await working(event.currentTarget as HTMLElement, () => state.client.completeEmailVerification(handle));
  if (result.kind === 'emailVerified') {
    const target = webAddress(result.redirectUrl);
    state.link = null;
    showResult({
      tone: 'success',
      title: 'Email verified',
      text: 'Your email is verified. You can now sign in.',
      action: target ? 'Continue' : 'Go to login',
      onAction: () => location.assign(target ?? pagePath('Identity/login', 'securityLink=verification'))
    });
    // The host names the page that comes after a verification, so nobody has to press for it.
    if (target) location.replace(target);
    return;
  }
  if (result.kind === 'temporarilyUnavailable') return unavailableNotice('linkVerify', result);
  linkFailure(result, 'Verification could not be confirmed. The link may have expired or been replaced. Request a new link.', 'verify');
}

const deviceLetters = (text: string) => text.toUpperCase().replace(/[^A-Z]/g, '');
const groupLetters = (letters: string) => letters.length > 4 ? letters.slice(0, 4) + '-' + letters.slice(4) : letters;

// The device's own code is in the address. A code that somebody decided on, or that is not on this page yet, is read again.
function placeOfDevice(place: string | undefined): string | null {
  state.query = new URLSearchParams(location.search);
  const code = deviceLetters(state.query.get('code') ?? '');
  if (!code) return 'deviceEntry';
  if (state.device?.state === 'pending' && deviceLetters(state.device.userCode) === code) return place === 'deviceAccount' ? place : 'deviceCheck';
  void startDevice();
  return null;
}

async function startDevice() {
  const code = deviceLetters(state.query.get('code') ?? '');
  startAt('deviceEntry', { hidden: true });
  if (!state.app) state.trail = history.state?.authTrail ?? [];
  const form = formOf('device');
  if (form) form.code.value = groupLetters(code.slice(0, 8));
  if (!code) return show('deviceEntry');
  if (!DEVICE_LETTERS.test(code)) {
    show('deviceEntry');
    return notice('deviceEntry', { title: CODE_NOT_COMPLETE });
  }
  showWorking('Checking the code…');
  deviceAnswer(await unlessLeft(state.client.readDevice(code)), 'deviceEntry');
}

async function submitDeviceCode(form: HTMLFormElement) {
  const code = deviceLetters(form.code.value);
  if (!code) return invalid(form.code, 'Enter the code shown on the device.');
  if (!DEVICE_LETTERS.test(code)) {
    notice('deviceEntry', { title: CODE_NOT_COMPLETE });
    return form.code.focus();
  }
  clearNotices('deviceEntry');
  deviceAnswer(await working(primaryOf(form), () => state.client.readDevice(code)), 'deviceEntry', code);
}

function deviceAddress(code: string | null) {
  const address = new URL(location.href);
  if (code) address.searchParams.set('code', groupLetters(code));
  else address.searchParams.delete('code');
  return address.href;
}

function deviceAnswer(result: any, screen: string, typed?: string) {
  const unusable = (text: string) => {
    // Back reads the code again.
    state.device = null;
    showResult({ tone: 'danger', icon: 'device', title: "This code can't be used", text, action: 'Enter another code', onAction: resetDevice });
  };
  const say = (title: string) => {
    if (state.view !== screen) show(screen);
    notice(screen, { title });
  };
  if (result.kind === 'device') {
    state.device = result;
    refreshText();
    if (result.state === 'pending') {
      formOf('deviceAccount')?.reset();
      // A typed code goes into the address, so that a reload and Back work as they do for a scanned one.
      if (typed) return open('deviceCheck', { address: deviceAddress(typed) });
      // The person had already pressed Continue for this code.
      state.place = (state.app ? state.place : history.state?.authPlace) === 'deviceAccount' ? 'deviceAccount' : 'deviceCheck';
      return show(state.place);
    }
    if (result.state === 'approved' && screen === 'deviceAccount') {
      return showResult({ tone: 'success', title: 'Done', text: '{0} is signed in as {1}.', bold: [result.clientName, result.accountName ?? ''], action: 'Enter another code', onAction: resetDevice });
    }
    if (result.state === 'denied' && screen === 'deviceCheck') {
      return showResult({ tone: 'danger', icon: 'device', title: 'Device not signed in', text: 'The device will not be signed in with this code.', action: 'Enter another code', onAction: resetDevice });
    }
    return unusable(({
      approved: 'This code was already used to sign the device in.',
      consumed: 'This code was already used to sign the device in.',
      expired: 'This code has expired. Start again on the device.'
    } as Record<string, string>)[result.state] ?? 'This code was refused. Start again on the device.');
  }
  if (result.kind === 'stepRequired') return say('This account has a step to finish first. Sign in with it normally once, then try again.');
  if (result.kind === 'temporarilyUnavailable') return say("We couldn't reach the sign-in service. Try again.");
  const messages: Record<string, string> = {
    invalidProof: 'Username or password is incorrect.',
    accountUnavailable: 'Username or password is incorrect.',
    attemptsExhausted: TOO_MANY,
    deviceSignInNotAllowed: "This account can't be used to sign in devices. An administrator can allow it.",
    passwordSignInDisabled: "Your account signs in with your organization's Microsoft account.",
    clientDenied: "This device can't be signed in here.",
    expired: 'This code has expired. Start again on the device.',
    expiredToken: 'This code has expired. Start again on the device.',
    accessDenied: 'This code was refused. Start again on the device.'
  };
  if (screen !== 'deviceAccount' && (result.reason === 'invalidGrant' || result.reason === 'invalidRequest')) {
    return say("We couldn't find that code. Check the code on the device and try again.");
  }
  if (['expired', 'expiredToken', 'accessDenied'].includes(result.reason)) return unusable(messages[result.reason]);
  // Somebody else decided first, or the device is gone: say what the code is now.
  if (screen !== 'deviceEntry' && !messages[result.reason] && state.device) {
    return void readDeviceAgain(state.device.userCode).then(() => {
      if (state.view === 'deviceCheck' || state.view === 'deviceAccount') notice(state.view, { title: NOT_COMPLETED });
    });
  }
  say(messages[result.reason] ?? NOT_COMPLETED);
}

async function readDeviceAgain(userCode: string) {
  showWorking('Checking the code…');
  deviceAnswer(await unlessLeft(state.client.readDevice(userCode)), 'deviceEntry');
}

function resetDevice() {
  state.device = null;
  formOf('device')?.reset();
  open('deviceEntry', { address: deviceAddress(null) });
}

async function denyDevice(event: Event) {
  clearNotices('deviceCheck');
  const userCode = state.device?.userCode ?? '';
  deviceAnswer(await working(event.currentTarget as HTMLElement, () => state.client.denyDevice(userCode)), 'deviceCheck');
}

async function approveDevice(form: HTMLFormElement) {
  if (!form.username.value.trim()) return invalid(form.username, 'Enter the username.');
  if (!form.password.value) return invalid(form.password, 'Enter the password.');
  clearNotices('deviceAccount');
  const userCode = state.device?.userCode ?? '';
  const result = await working(primaryOf(form), () => state.client.approveDevice(userCode, { username: form.username.value, password: form.password.value }));
  deviceAnswer(result, 'deviceAccount');
}
