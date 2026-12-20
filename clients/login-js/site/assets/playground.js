import * as LoginJS from '/dist/index.js';
import { mountAuthPages } from '/dist/auth-pages/index.js';
import { highlight } from '/assets/site.js';
import { ACCOUNTS, CODE, DEMO_API, DEMO_IDENTITY, demoIdentity } from '/assets/demo-identity.js';

const $ = (id) => document.getElementById(id);
const params = new URLSearchParams(location.search);
const REAL = params.get('identity');
const SETTINGS_KEY = 'loginjs-playground.settings';
const DEFAULTS = {
  latency: 400,
  tokenSeconds: 900,
  beforeExpiry: true,
  interval: false,
  everySeconds: 30,
  screen: 'login',
  language: 'en-US',
  organization: '',
  primaryColor: '#f8cb4e',
  logo: '',
  footnote: '',
  microsoft: false,
  google: false
};
const SCRIPT = `// Runs against the client the settings make. Ctrl+Enter runs it again.
const first = await auth.signIn({ username: 'mfa', password: 'any-password' });
log(first);

if (first.kind === 'mfaRequired') {
  log(await auth.completeMfa('${CODE}'));
}

log(auth.getUser());
const orders = await auth.fetch('${DEMO_API}/orders');
log(orders.status, await orders.json());`;

const settings = { ...DEFAULTS, ...JSON.parse(localStorage.getItem(SETTINGS_KEY) ?? '{}') };
const form = $('settings');
const logList = $('log');
let auth = null;
let raw = null;
let unmountPages = null;

// The log ---------------------------------------------------------------------------------------------------------
const time = () => new Date().toLocaleTimeString([], { hour12: false });
const pretty = (value) => typeof value === 'string' ? value : JSON.stringify(value, null, 2);

function log(type, title, detail, tone = '') {
  const item = document.createElement('li');
  item.className = type + (tone ? ' ' + tone : '');
  const head = document.createElement(detail === undefined ? 'div' : 'summary');
  head.innerHTML = '<time></time><span class="what"></span>';
  head.querySelector('time').textContent = time();
  head.querySelector('.what').textContent = title;
  if (detail === undefined) item.append(head);
  else {
    const box = document.createElement('details');
    const body = document.createElement('pre');
    body.textContent = pretty(detail);
    box.append(head, body);
    item.append(box);
  }
  logList.prepend(item);
  while (logList.children.length > 200) logList.lastElementChild.remove();
}

const toneOf = (kind) => ({ signedIn: 'ok', tokenAvailable: 'ok', mfaRequired: 'step', stepRequired: 'step', returnToLogin: 'step', refused: 'stop', signInRequired: 'stop', temporarilyUnavailable: 'wait' })[kind] ?? '';

function logRequest({ method, path, url, status, sent, answer, ms }) {
  const host = new URL(url).host;
  const tone = status === 0 ? 'wait' : status >= 400 ? 'stop' : 'ok';
  log('request', `${method} ${host}${path} → ${status || 'no answer'} · ${ms} ms`, { sent, answer }, tone);
}

async function loggingFetch(input, init = {}) {
  const request = new Request(input, init);
  const url = new URL(request.url);
  const started = performance.now();
  let sent;
  try { sent = init.body ? JSON.parse(init.body) : undefined; } catch { sent = init.body; }
  try {
    const response = await fetch(input, init);
    response.clone().text().then((text) => {
      let answer = text;
      try { answer = JSON.parse(text); } catch {}
      logRequest({ method: request.method, url: url.href, path: url.pathname, status: response.status, sent, answer, ms: Math.round(performance.now() - started) });
    });
    return response;
  } catch (error) {
    logRequest({ method: request.method, url: url.href, path: url.pathname, status: 0, sent, answer: error.message, ms: Math.round(performance.now() - started) });
    throw error;
  }
}

// The client ------------------------------------------------------------------------------------------------------
const identity = REAL ? null : demoIdentity({ latency: settings.latency, tokenSeconds: settings.tokenSeconds, onRequest: logRequest });

function watched(client) {
  return new Proxy(client, {
    get(target, name) {
      const value = target[name];
      if (typeof value !== 'function' || ['onUserChange', 'getUser', 'dispose'].includes(name)) return value;
      return (...args) => {
        const answer = value.apply(target, args);
        if (answer && typeof answer.then === 'function') {
          answer.then(
            (result) => { if (result?.kind) log('result', `${String(name)}() → ${result.kind}${result.reason ? ' · ' + result.reason : result.step ? ' · ' + result.step : ''}`, result, toneOf(result.kind)); },
            (error) => log('result', `${String(name)}() threw ${error.name}`, error.result ?? error.message, 'stop')
          );
        }
        return answer;
      };
    }
  });
}

function refreshOptions() {
  return { beforeExpiry: settings.beforeExpiry, ...(settings.interval ? { everySeconds: Math.max(10, Number(settings.everySeconds) || 30) } : {}) };
}

function makeClient() {
  raw?.dispose();
  raw = LoginJS.create(REAL
    ? { identityUrl: REAL, appId: params.get('app') ?? 'test-client', storageKey: 'loginjs-playground.session', refresh: refreshOptions(), fetch: loggingFetch }
    : {
        identityUrl: DEMO_IDENTITY,
        appId: 'demo-app',
        storageKey: 'loginjs-playground.demo',
        refresh: refreshOptions(),
        fetch: identity.fetch,
        navigate: (url) => log('note', 'The browser would now open ' + url)
      });
  auth = watched(raw);
  window.auth = auth;
  auth.onUserChange((user) => {
    showUser(user);
    log('user', user ? `onUserChange → ${user.fullName || user.username}` : 'onUserChange → null', user ?? null);
  });
  showUser(auth.getUser());
}

function showUser(user) {
  $('user').textContent = JSON.stringify(user, null, 2);
  $('who').textContent = user ? 'Signed in as ' + (user.fullName || user.username) : 'Signed out';
  $('who').dataset.in = String(!!user);
}

// Calls -----------------------------------------------------------------------------------------------------------
const show = (value) => { $('result').textContent = JSON.stringify(value, null, 2); };
const run = async (call) => {
  try { show(await call()); } catch (error) { show({ error: error.message }); }
};

$('sign-in').addEventListener('submit', (event) => {
  event.preventDefault();
  run(() => auth.signIn({ username: $('username').value, password: $('password').value }));
});
$('mfa').addEventListener('submit', (event) => {
  event.preventDefault();
  run(() => auth.completeMfa($('code').value));
});
$('new-password').addEventListener('submit', (event) => {
  event.preventDefault();
  run(() => auth.changePassword($('new-password-value').value));
});
$('page').addEventListener('click', () => run(() => auth.signInWithPage({ returnUrl: '/signed-in' })));
$('token').addEventListener('click', () => run(() => auth.getToken()));
$('renew').addEventListener('click', () => run(() => auth.getToken({ renew: true })));
$('fetch').addEventListener('click', () => run(async () => {
  const address = REAL ? new URL('/api/identity/v2/providers', REAL).href : DEMO_API + '/orders';
  const response = await auth.fetch(address);
  return { status: response.status, body: await response.json().catch(() => null) };
}));
$('sign-out').addEventListener('click', () => run(async () => { await auth.signOut(); return 'signed out'; }));

// Auth pages ------------------------------------------------------------------------------------------------------
function pagesConfig() {
  const config = {
    languages: [settings.language, ...['en-US', 'ar-IQ', 'ku-IQ', 'ru-RU'].filter((item) => item !== settings.language)],
    primaryColor: settings.primaryColor,
    providers: { microsoft: settings.microsoft, google: settings.google }
  };
  for (const name of ['organization', 'logo', 'footnote']) if (settings[name]) config[name] = settings[name];
  return config;
}

// The auth pages keep one state per document, so mounts run one after another and only the latest one wanted runs.
let queue = Promise.resolve();
let wanted = 0;
function mountPages() {
  const ticket = ++wanted;
  queue = queue.then(() => ticket === wanted ? mountNow() : undefined).catch((error) => log('note', 'The pages could not mount: ' + error.message));
  return queue;
}

async function mountNow() {
  unmountPages?.();
  unmountPages = null;
  const root = $('pages-root');
  root.replaceChildren();
  if ($('panel-pages').hidden) return;
  localStorage.removeItem('ShiftSettings');
  let done = false;
  const unmount = await mountAuthPages({
    root,
    client: auth,
    config: pagesConfig(),
    screen: settings.screen,
    returnUrl: '/playground',
    onSignedIn: (returnUrl) => {
      done = true;
      unmountPages?.();
      unmountPages = null;
      log('note', 'onSignedIn → ' + returnUrl);
      signedInCard(root);
    }
  });
  if (done) unmount();
  else unmountPages = unmount;
}

function signedInCard(root) {
  const user = auth.getUser();
  root.innerHTML = '<div class="signed-in"><p></p><button class="button small" type="button">signOut</button></div>';
  root.querySelector('p').textContent = `The pages called onSignedIn and unmounted. ${user?.fullName || user?.username || 'The user'} is signed in.`;
  root.querySelector('button').addEventListener('click', async () => {
    await auth.signOut();
    mountPages();
  });
}

// Your code -------------------------------------------------------------------------------------------------------
const script = $('script');
script.value = localStorage.getItem('loginjs-playground.script') ?? (REAL ? `const result = await auth.getToken();\nlog(result);\nlog(auth.getUser());` : SCRIPT);

async function runScript() {
  localStorage.setItem('loginjs-playground.script', script.value);
  const output = $('output');
  output.textContent = '';
  const write = (...values) => { output.textContent += values.map(pretty).join(' ') + '\n'; };
  try {
    const AsyncFunction = (async () => {}).constructor;
    await new AsyncFunction('auth', 'log', 'LoginJS', script.value)(auth, write, LoginJS);
  } catch (error) {
    write('Error: ' + error.message);
  }
}
$('run').addEventListener('click', runScript);
script.addEventListener('keydown', (event) => {
  if (event.key === 'Enter' && (event.ctrlKey || event.metaKey)) {
    event.preventDefault();
    runScript();
  } else if (event.key === 'Tab' && !event.shiftKey) {
    event.preventDefault();
    script.setRangeText('  ', script.selectionStart, script.selectionEnd, 'end');
  }
});

// Settings --------------------------------------------------------------------------------------------------------
const CLIENT_SETTINGS = ['beforeExpiry', 'interval', 'everySeconds'];
const PAGE_SETTINGS = ['screen', 'language', 'organization', 'primaryColor', 'logo', 'footnote', 'microsoft', 'google'];

function fillForm() {
  form.elements.server.value = REAL ? 'real' : 'demo';
  form.elements.identity.value = REAL ?? '';
  form.elements.app.value = params.get('app') ?? '';
  for (const [name, value] of Object.entries(settings)) {
    const field = form.elements[name];
    if (!field) continue;
    if (field.type === 'checkbox') field.checked = !!value;
    else field.value = value;
  }
  for (const node of form.querySelectorAll('[data-show]')) node.hidden = node.dataset.show !== form.elements.server.value;
  form.elements.latencyOut.value = settings.latency + ' ms';
  form.elements.tokenOut.value = settings.tokenSeconds >= 120 ? Math.round(settings.tokenSeconds / 60) + ' min' : settings.tokenSeconds + ' s';
}

form.addEventListener('submit', (event) => event.preventDefault());
form.addEventListener('input', (event) => {
  const field = event.target;
  if (field.name === 'server') {
    for (const node of form.querySelectorAll('[data-show]')) node.hidden = node.dataset.show !== field.value;
    if (field.value === 'demo' && REAL) location.assign('/playground');
    return;
  }
  if (!(field.name in DEFAULTS)) return;
  settings[field.name] = field.type === 'checkbox' ? field.checked : field.type === 'range' || field.type === 'number' ? Number(field.value) : field.value;
  localStorage.setItem(SETTINGS_KEY, JSON.stringify(settings));
  fillForm();
  if (identity) Object.assign(identity.settings, { latency: settings.latency, tokenSeconds: settings.tokenSeconds });
  if (CLIENT_SETTINGS.includes(field.name)) {
    makeClient();
    log('note', 'New client: refresh ' + JSON.stringify(refreshOptions()));
    mountPages();
  }
  if (PAGE_SETTINGS.includes(field.name)) schedulePages();
  writeSetup();
});

let pagesTimer;
const schedulePages = () => {
  clearTimeout(pagesTimer);
  pagesTimer = setTimeout(mountPages, 300);
};

$('connect').addEventListener('click', () => {
  const address = form.elements.identity.value.trim();
  if (!address) return form.elements.identity.focus();
  const next = new URLSearchParams({ identity: address });
  if (form.elements.app.value.trim()) next.set('app', form.elements.app.value.trim());
  location.assign('/playground?' + next);
});
$('reset-settings').addEventListener('click', () => {
  localStorage.removeItem(SETTINGS_KEY);
  localStorage.removeItem('loginjs-playground.script');
  localStorage.removeItem('loginjs-playground.demo');
  location.assign('/playground');
});

function writeSetup() {
  const refresh = refreshOptions();
  const options = [
    `  identityUrl: '${REAL ?? 'https://identity.example.com'}'`,
    `  appId: '${REAL ? params.get('app') ?? 'test-client' : 'my-app'}'`
  ];
  if (!refresh.beforeExpiry || refresh.everySeconds) {
    const parts = [];
    if (!refresh.beforeExpiry) parts.push('beforeExpiry: false');
    if (refresh.everySeconds) parts.push('everySeconds: ' + refresh.everySeconds);
    options.push(`  refresh: { ${parts.join(', ')} }`);
  }
  const config = pagesConfig();
  config.languages = config.languages[0] === 'en-US' ? undefined : [config.languages[0]];
  if (config.primaryColor === DEFAULTS.primaryColor) delete config.primaryColor;
  if (!config.providers.microsoft && !config.providers.google) delete config.providers;
  else config.providers = Object.fromEntries(Object.entries(config.providers).filter(([, on]) => on));
  const configText = JSON.stringify(config, null, 2).replace(/"(\w+)":/g, '$1:').replaceAll('"', "'").split('\n').join('\n  ');
  $('setup-code').innerHTML = highlight(`import { create } from '@shift-software/login-js';
import { mountAuthPages } from '@shift-software/login-js/auth-pages';

const auth = create({
${options.join(',\n')}
});

await mountAuthPages({
  root: document.getElementById('sign-in'),
  client: auth,${settings.screen !== 'login' ? `\n  screen: '${settings.screen}',` : ''}
  config: ${configText}
});`);
}

// Tabs and start --------------------------------------------------------------------------------------------------
const tabs = [...document.querySelectorAll('.work [role=tab]')];
function select(tab) {
  for (const other of tabs) {
    const chosen = other === tab;
    other.setAttribute('aria-selected', String(chosen));
    other.tabIndex = chosen ? 0 : -1;
    $(other.getAttribute('aria-controls')).hidden = !chosen;
  }
  history.replaceState(null, '', location.pathname + location.search + (tab.id === 'tab-calls' ? '' : '#' + tab.id.slice(4)));
  mountPages();
}
for (const tab of tabs) {
  tab.addEventListener('click', () => select(tab));
  tab.addEventListener('keydown', (event) => {
    const step = { ArrowRight: 1, ArrowLeft: -1 }[event.key];
    if (!step) return;
    const next = tabs.at((tabs.indexOf(tab) + step) % tabs.length);
    select(next);
    next.focus();
  });
}

for (const account of ACCOUNTS) {
  const item = document.createElement('li');
  const pick = document.createElement('button');
  pick.type = 'button';
  pick.textContent = account.username;
  pick.addEventListener('click', () => {
    $('username').value = account.username;
    $('password').value = 'any-password';
    select($('tab-calls'));
    $('sign-in').querySelector('button').focus();
  });
  item.append(pick, document.createTextNode(account.does));
  $('accounts').append(item);
}

$('clear-log').addEventListener('click', () => logList.replaceChildren());
$('only-network').addEventListener('change', (event) => logList.classList.toggle('only-network', event.target.checked));

$('username').value = REAL ? 'dev-plain' : 'jane';
$('password').value = REAL ? '' : 'any-password';
fillForm();
makeClient();
writeSetup();
log('note', REAL ? 'Connected to ' + REAL : 'Identity runs in this page. Try the accounts on the left.');

if (location.pathname === '/Auth/Token') {
  run(async () => {
    const result = await auth.handleRedirect();
    if (result.kind === 'signedIn') history.replaceState(null, '', result.returnUrl);
    return result;
  });
}
const opened = tabs.find((tab) => location.hash === '#' + tab.id.slice(4));
if (opened) select(opened);
