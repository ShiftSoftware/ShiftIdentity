import { mountAuthPages } from '/dist/auth-pages/index.js';
import { GROUPS, STATES, fakeIdentity, play, storedSession } from '/playground/states.js';

const BRANDING = ['organization', 'title', 'logo', 'icon', 'footnote', 'primaryColor'];
const LOOK = ['lang', 'dir', 'microsoft', 'google', 'brand', ...BRANDING];
const svg = (size) => 'data:image/svg+xml,' + encodeURIComponent(`<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 32" width="${size}" height="${size}"><rect width="32" height="32" rx="9" fill="#0f766e"/><path d="M9 21.5 16 9l7 12.5z" fill="none" stroke="#fff" stroke-width="2.6" stroke-linejoin="round"/></svg>`);
const SAMPLE = {
  organization: 'Northwind',
  title: 'Sign in to Northwind',
  logo: svg(64),
  icon: svg(32),
  primaryColor: '#0f766e',
  footnote: '© Northwind'
};

const $ = (id) => document.getElementById(id);
const query = new URLSearchParams(location.search);
const current = STATES.find((item) => item.id === query.get('state')) ?? STATES[0];
const look = Object.fromEntries(LOOK.filter((name) => query.get(name)).map((name) => [name, query.get(name)]));
let ours = false;

function addressOf(item, values) {
  const { hash = '', ...open } = item.open;
  return '/pages?' + new URLSearchParams({ state: item.id, ...open, ...values }) + hash;
}

function go(item, values = look) {
  const address = addressOf(item, values);
  const same = address.split('#')[0] === location.pathname + location.search;
  ours = true;
  location.assign(address);
  // An address that differs only in its hash does not load the page again by itself.
  if (same) location.reload();
}

function drawStates() {
  for (const [group, states] of GROUPS) {
    const section = document.createElement('section');
    const title = document.createElement('h3');
    title.textContent = group;
    section.append(title);
    for (const item of states) {
      const button = document.createElement('button');
      button.type = 'button';
      button.textContent = item.name;
      button.dataset.state = item.id;
      button.dataset.find = (group + ' ' + item.name).toLowerCase();
      if (item.id === current.id) button.setAttribute('aria-current', 'true');
      button.addEventListener('click', () => go(item));
      section.append(button);
    }
    $('states').append(section);
  }
  $('search').addEventListener('input', () => {
    const words = $('search').value.toLowerCase().split(/\s+/);
    for (const section of $('states').children) {
      for (const button of section.querySelectorAll('button')) button.hidden = !words.every((word) => button.dataset.find.includes(word));
      section.hidden = !section.querySelector('button:not([hidden])');
    }
  });
}

function drawBar() {
  $('current').textContent = current.name;
  $('open').title = current.group + ': ' + current.name;
  const showPanel = (open) => {
    $('panel').hidden = !open;
    $('open').setAttribute('aria-expanded', String(open));
    sessionStorage.setItem('playground-open', String(open));
    if (open) $('states').querySelector('[aria-current]')?.scrollIntoView({ block: 'center' });
  };
  $('open').addEventListener('click', () => showPanel($('panel').hidden));
  $('close').addEventListener('click', () => {
    showPanel(false);
    $('open').focus();
  });
  $('panel').addEventListener('keydown', (event) => {
    if (event.key === 'Escape') $('close').click();
  });
  const index = STATES.findIndex((item) => item.id === current.id);
  $('previous').addEventListener('click', () => go(STATES.at(index - 1)));
  $('next').addEventListener('click', () => go(STATES[(index + 1) % STATES.length]));
  showPanel(sessionStorage.getItem('playground-open') === 'true');
}

const valueOf = (field) => field.type === 'checkbox' && !field.checked ? '' : field.value;

function drawLook() {
  const form = $('look');
  for (const [name, value] of Object.entries(look)) {
    const field = form.elements[name];
    if (field.type === 'checkbox') field.checked = true;
    else field.value = value;
  }
  $('own').hidden = look.brand !== 'own';
  form.addEventListener('submit', (event) => event.preventDefault());
  form.addEventListener('change', () => {
    const own = form.elements.brand.value === 'own';
    go(current, Object.fromEntries(LOOK.map((name) => [name, valueOf(form.elements[name])]).filter(([name, value]) =>
      value && (own || !BRANDING.includes(name)) && !(name === 'lang' && value === 'en-US'))));
  });
}

function toast(text) {
  $('toast').textContent = text;
  $('toast').hidden = false;
}

// The pages end by leaving: to the app, to Microsoft, to the home page. Here they stay and say where they would go.
globalThis.navigation?.addEventListener('navigate', (event) => {
  if (ours || event.destination.sameDocument || event.userInitiated || event.navigationType === 'reload' || !event.cancelable) return;
  event.preventDefault();
  toast('The page would now go to ' + event.destination.url.replace(location.origin, ''));
});

const config = {
  languages: ['en-US', 'ar-IQ', 'ku-IQ', 'ru-RU'].map((culture) => look.dir ? { culture, rtl: look.dir === 'rtl' } : culture),
  providers: { microsoft: !!(current.offers || look.microsoft), google: !!(current.offers || look.google) },
  ...(look.brand === 'sample' ? SAMPLE : look.brand === 'own' ? Object.fromEntries(BRANDING.map((name) => [name, look[name]])) : {})
};

drawStates();
drawBar();
drawLook();
if (!query.get('state')) history.replaceState(null, '', addressOf(current, look));

const identity = fakeIdentity(current.answers);
globalThis.fetch = identity.fetch;
globalThis.identityCalls = identity.calls;
globalThis.identityAnswers = identity.answers;
localStorage.removeItem('ShiftSettings');
if (current.session) localStorage.setItem('token', storedSession);
else localStorage.removeItem('token');
if (current.provider) localStorage.setItem('loginjs.session.provider', JSON.stringify({ provider: current.provider, verifier: 'demo', returnUrl: 'orders' }));

// Some states never finish loading, so this does not wait for the pages.
void mountAuthPages({ config });
try {
  await play(current);
  document.documentElement.dataset.playground = 'ready';
} catch (error) {
  toast(error.message);
  document.documentElement.dataset.playground = 'failed';
}
identity.slowDown(600);
document.body.classList.remove('getting-ready');
