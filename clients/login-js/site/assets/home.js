import { create } from '/dist/index.js';
import { mountAuthPages } from '/dist/auth-pages/index.js';
import { highlight } from '/assets/site.js';
import { ACCOUNTS, WRONG_PASSWORD, demoIdentity } from '/assets/demo-identity.js';

const STORAGE_KEY = 'shift-login-js-site.session';
const START = `import { create } from '@shift-software/login-js';
import { mountAuthPages } from '@shift-software/login-js/auth-pages';

const auth = create({
  identityUrl: 'https://identity.example.test'
});

const unmount = await mountAuthPages({
  root: document.getElementById('sign-in'),
  client: auth,
  config: {
    organization: 'Northwind',
    primaryColor: '#f8cb4e',
    languages: ['en-US'],
    providers: { microsoft: false, google: false }
  },
  onSignedIn: () => {
    unmount();
    showApp(auth); // your app takes over here
  }
});`;

const TRIES = {
  arabic: (code) => code.replace(/languages: \[[^\]]*\]/, "languages: ['ar-IQ', 'en-US']"),
  teal: (code) => code.replace(/primaryColor: '[^']*'/, "primaryColor: '#0f766e'").replace(/organization: '[^']*'/, "organization: 'Contoso'"),
  providers: (code) => code.replace(/providers: \{[^}]*\}/, 'providers: { microsoft: true, google: true }'),
  reset: () => START
};

const $ = (id) => document.getElementById(id);
const source = $('source');
const paint = document.querySelector('.paint code');
const lines = document.querySelector('.lines');
const currentLine = document.querySelector('.current-line');
const stage = $('sign-in');
const state = $('editor-state');
const errorBox = $('editor-error');

const LIT = ['signedIn', 'tokenAvailable', 'mfaRequired', 'stepRequired', 'returnToLogin', 'refused', 'signInRequired', 'temporarilyUnavailable'];
const identity = demoIdentity({ latency: 450 });
let current = { client: null, unmount: null, timers: [] };
let generation = 0;

function light(call, result) {
  const kind = result?.kind;
  if (!LIT.includes(kind)) return;
  for (const item of $('signal').children) item.toggleAttribute('data-lit', item.dataset.kind === kind);
  const detail = result.reason ? `, reason: '${result.reason}'` : result.step ? `, step: '${result.step}'` : '';
  $('last-call').innerHTML = `auth.${call}() → <b>{ kind: '${kind}'${detail} }</b>`;
}

// Every async call of the client lights the outcome it answers with, whoever makes it: the auth pages or the app.
const unwatched = new WeakMap();
function watched(client) {
  const proxy = new Proxy(client, {
    get(target, name) {
      const value = target[name];
      if (typeof value !== 'function' || name === 'onUserChange' || name === 'getUser' || name === 'dispose') return value;
      return (...args) => {
        const answer = value.apply(target, args);
        if (answer && typeof answer.then === 'function') answer.then((result) => light(String(name), result), () => {});
        return answer;
      };
    }
  });
  unwatched.set(proxy, client);
  return proxy;
}

function notice(text) {
  stage.querySelector('.notice')?.remove();
  const note = document.createElement('p');
  note.className = 'notice';
  note.role = 'status';
  note.textContent = text;
  stage.append(note);
  setTimeout(() => note.remove(), 4000);
}

const clock = (ms) => {
  const seconds = Math.max(0, Math.round(ms / 1000));
  return Math.floor(seconds / 60) + ':' + String(seconds % 60).padStart(2, '0');
};

function showApp(auth) {
  const user = auth.getUser();
  const view = document.createElement('div');
  view.className = 'welcome';
  view.innerHTML = `
    <h3></h3>
    <p>Your app has the user. This is what <code>getUser()</code> gives it.</p>
    <dl>
      <dt>username</dt><dd data-f="username"></dd>
      <dt>emails</dt><dd data-f="email"></dd>
      <dt>accessTrees</dt><dd data-f="trees"></dd>
      <dt>token renews in</dt><dd data-f="renews">…</dd>
    </dl>
    <div class="actions">
      <button type="button" class="primary" data-a="fetch">auth.fetch('/orders')</button>
      <button type="button" data-a="token">getToken()</button>
      <button type="button" data-a="out">signOut()</button>
    </div>
    <pre hidden></pre>`;
  view.querySelector('h3').textContent = 'Welcome, ' + (user?.fullName || user?.username);
  view.querySelector('[data-f=username]').textContent = user?.username ?? '';
  view.querySelector('[data-f=email]').textContent = user?.emails?.[0]?.email ?? '';
  view.querySelector('[data-f=trees]').textContent = String(user?.accessTrees?.length ?? 0) + ' trees';
  const out = view.querySelector('pre');
  const print = (value) => { out.hidden = false; out.textContent = typeof value === 'string' ? value : JSON.stringify(value, null, 2); };
  view.addEventListener('click', async (event) => {
    const action = event.target.closest('[data-a]')?.dataset.a;
    if (action === 'fetch') {
      const response = await auth.fetch('https://api.example.test/orders');
      print({ status: response.status, body: await response.json() });
    } else if (action === 'token') {
      const result = await auth.getToken();
      print({ ...result, token: result.token ? result.token.slice(0, 24) + '…' : undefined });
    } else if (action === 'out') {
      await auth.signOut();
      run();
    }
  });
  stage.replaceChildren(view);
  const quiet = unwatched.get(auth) ?? auth;
  const tick = async () => {
    const result = await quiet.getToken();
    if (result.kind === 'tokenAvailable') view.querySelector('[data-f=renews]').textContent = clock(result.expiresAt - 60_000 - Date.now());
  };
  tick();
  current.timers.push(setInterval(tick, 1000));
}

function teardown() {
  current.timers.forEach(clearInterval);
  try { current.unmount?.(); } catch {}
  current.client?.dispose();
  current = { client: null, unmount: null, timers: [] };
  localStorage.removeItem(STORAGE_KEY);
  localStorage.removeItem('ShiftSettings');
  stage.replaceChildren();
}

// The auth pages keep one state per document, so runs go one after another and only the latest one wanted runs.
let queue = Promise.resolve();
function run() {
  const mine = ++generation;
  queue = queue.then(() => mine === generation ? runNow(mine) : undefined);
  return queue;
}

async function runNow(mine) {
  teardown();
  errorBox.hidden = true;
  state.dataset.state = 'busy';
  state.textContent = 'Running';
  const body = source.value.replace(/^\s*import\s[^;]*;?\s*$/gm, '');
  const createHere = (options = {}) => {
    const client = create({
      ...options,
      fetch: identity.fetch,
      storageKey: STORAGE_KEY,
      navigate: (url) => notice('In a real app the browser would now open ' + new URL(url).host + '.')
    });
    current.client = client;
    return watched(client);
  };
  const mountHere = async (options = {}) => {
    const unmount = await mountAuthPages(options);
    current.unmount = unmount;
    return unmount;
  };
  try {
    const program = new Function('create', 'mountAuthPages', 'showApp', 'LoginJS', `return (async () => {\n${body}\n})();`);
    await program(createHere, mountHere, showApp, { create: createHere });
    if (mine !== generation) return;
    state.dataset.state = 'ok';
    state.textContent = 'Running';
  } catch (error) {
    if (mine !== generation) return;
    state.dataset.state = 'error';
    state.textContent = 'Stopped';
    errorBox.hidden = false;
    errorBox.textContent = error.message;
  }
}

function repaint() {
  paint.innerHTML = highlight(source.value) + '\n';
  lines.textContent = source.value.split('\n').map((_, index) => index + 1).join('\n');
  source.rows = source.value.split('\n').length;
}

function markLine() {
  const index = source.value.slice(0, source.selectionStart).split('\n').length - 1;
  currentLine.style.top = `${14 + index * 13 * 1.7}px`;
}
for (const type of ['input', 'keyup', 'click', 'select', 'focus']) source.addEventListener(type, markLine);

let pause;
source.addEventListener('input', () => {
  repaint();
  state.dataset.state = 'busy';
  state.textContent = 'Editing';
  clearTimeout(pause);
  pause = setTimeout(run, 600);
});
source.addEventListener('keydown', (event) => {
  if (event.key !== 'Tab' || event.shiftKey) return;
  event.preventDefault();
  source.setRangeText('  ', source.selectionStart, source.selectionEnd, 'end');
  source.dispatchEvent(new Event('input'));
});

for (const button of document.querySelectorAll('[data-try]')) {
  button.addEventListener('click', () => {
    source.value = TRIES[button.dataset.try](source.value);
    repaint();
    run();
  });
}

for (const account of ACCOUNTS) {
  const item = document.createElement('li');
  const fill = document.createElement('button');
  fill.type = 'button';
  fill.textContent = account.username;
  fill.title = 'Fill in ' + account.username;
  fill.addEventListener('click', () => {
    const form = stage.querySelector('form[data-form="signIn"]');
    if (!form) return notice('Sign out first, or start over, to see the sign-in form.');
    form.elements.username.value = account.username;
    form.elements.password.value = 'any-password';
    form.elements.password.focus();
  });
  item.append(fill, document.createTextNode(account.does));
  $('accounts').append(item);
}
const wrong = document.createElement('li');
const word = document.createElement('code');
word.textContent = WRONG_PASSWORD;
wrong.append(document.createTextNode('Any account with the password '), word, document.createTextNode(' is refused'));
$('accounts').append(wrong);

for (const tab of document.querySelectorAll('#stacks [role=tab]')) {
  tab.addEventListener('click', () => select(tab));
  tab.addEventListener('keydown', (event) => {
    const tabs = [...tab.parentElement.children];
    const step = { ArrowRight: 1, ArrowLeft: -1 }[event.key];
    if (!step) return;
    const next = tabs.at((tabs.indexOf(tab) + step) % tabs.length);
    select(next);
    next.focus();
  });
}
function select(tab) {
  for (const other of tab.parentElement.children) {
    const chosen = other === tab;
    other.setAttribute('aria-selected', String(chosen));
    other.tabIndex = chosen ? 0 : -1;
    $(other.getAttribute('aria-controls')).hidden = !chosen;
  }
}

source.value = START;
repaint();
run();
