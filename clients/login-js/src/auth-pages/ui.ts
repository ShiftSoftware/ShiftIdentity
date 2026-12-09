import { state } from './state.ts';

const STEPPED = ['access', 'reset', 'recovery'];

export const $ = <T extends Element = HTMLElement>(selector: string, root: ParentNode = state.root) => root.querySelector(selector) as T;
export const $$ = <T extends Element = HTMLElement>(selector: string, root: ParentNode = state.root) => [...root.querySelectorAll<T>(selector)];
export const part = <T extends Element = HTMLElement>(name: string) => $<T>(`[data-part="${name}"]`);
export const screenOf = (name: string) => $(`[data-screen="${name}"]`);
export const formOf = (name: string) => $<HTMLFormElement>(`form[data-form="${name}"]`);

export const t = (text: string, ...values: string[]) =>
  (state.dictionary[text] || text).replace(/\{(\d)\}/g, (_, index) => values[Number(index)] ?? '');

export function setText(name: string, text: string) {
  const element = part(name);
  if (element) element.textContent = text;
}

export function bold(name: string, template: string, ...values: string[]) {
  const element = part(name);
  if (!element) return;
  element.replaceChildren();
  for (const piece of (state.dictionary[template] || template).split(/(\{\d\})/)) {
    const match = /^\{(\d)\}$/.exec(piece);
    if (match) {
      const strong = document.createElement('strong');
      strong.textContent = values[Number(match[1])] ?? '';
      element.append(strong);
    } else if (piece) {
      element.append(piece);
    }
  }
}

export function translateStatic(root: ParentNode = state.root) {
  for (const element of $$('[data-t]', root)) element.textContent = t(element.dataset.t!);
  for (const element of $$('[data-label]', root)) element.setAttribute('aria-label', t(element.dataset.label!));
  for (const button of $$('[data-reveal]', root)) button.setAttribute('aria-label', t(button.getAttribute('aria-pressed') === 'true' ? 'Hide' : 'Show'));
}

function duration(name: string) {
  const value = getComputedStyle(state.host).getPropertyValue(name).trim();
  const number = parseFloat(value);
  if (Number.isNaN(number)) return 0;
  return value.endsWith('ms') ? number : number * 1000;
}

export function closeLanguageMenu() {
  part('language')?.classList.remove('open');
  part('languageButton')?.setAttribute('aria-expanded', 'false');
}

let settleTimer = 0;

export function show(name: string, { back = false, keepTrail = false } = {}) {
  closeLanguageMenu();
  const from = state.view;
  if (!keepTrail && !back && from !== name && STEPPED.includes(name) && from && ['signIn', 'access'].includes(from)) {
    state.trail.push(from);
    if (!state.app) history.pushState({ authScreen: name }, '');
  }
  if (!STEPPED.includes(name)) state.trail = [];
  state.view = name;

  const card = part('card');
  const incoming = screenOf(name);
  part('back')?.classList.toggle('shown', state.trail.length > 0);
  card.setAttribute('aria-busy', String(name === 'working'));

  if (state.booting) {
    if (name !== 'working') state.booting = false;
    for (const screen of $$('[data-screen]')) {
      screen.classList.remove('current', 'entering', 'leaving', 'backward');
      screen.inert = screen !== incoming;
    }
    incoming.classList.add('current');
    card.classList.add('ready');
    focusScreen(incoming);
    return;
  }

  const outgoing = from ? screenOf(from) : null;
  if (outgoing === incoming) return focusScreen(incoming);
  const viewport = part('viewport');
  viewport.style.height = viewport.offsetHeight + 'px';
  for (const screen of $$('[data-screen]')) {
    screen.classList.remove('entering', 'leaving', 'backward');
    screen.inert = screen !== incoming;
  }
  if (outgoing) {
    outgoing.classList.remove('current');
    outgoing.classList.add('leaving');
    if (back) outgoing.classList.add('backward');
  }
  incoming.classList.add('current', 'entering');
  if (back) incoming.classList.add('backward');

  const height = incoming.offsetHeight;
  requestAnimationFrame(() => { viewport.style.height = height + 'px'; });
  clearTimeout(settleTimer);
  settleTimer = window.setTimeout(() => {
    viewport.style.height = '';
    outgoing?.classList.remove('leaving', 'backward');
    incoming.classList.remove('entering', 'backward');
  }, duration('--slide') + 40);
  focusScreen(incoming);
}

function focusScreen(screen: HTMLElement) {
  requestAnimationFrame(() => {
    const active = document.activeElement;
    if (active && screen.contains(active) && active.matches('input, button')) return;
    const input = $('input:not([hidden]):not([type="hidden"])', screen);
    if (input && matchMedia('(pointer: fine)').matches) input.focus({ preventScroll: true });
    else $('h1', screen)?.focus({ preventScroll: true });
  });
}

export interface Notice {
  title?: string;
  text?: string;
  reference?: string;
  link?: { text: string; href: string } | null;
  tone?: 'error' | 'info' | 'success';
  slot?: 'error' | 'info';
}

export function notice(screen: string, { title = '', text = '', reference = '', link = null, tone = 'error', slot = 'error' }: Notice) {
  const target = $(`[data-notice="${slot}"]`, screenOf(screen));
  const template = $<HTMLTemplateElement>('template[data-template="notice"]');
  if (!target || !template) return;
  let region = $('[data-part="noticeRegion"]', target);
  if (!region) {
    region = template.content.firstElementChild!.cloneNode(true) as HTMLElement;
    target.append(region);
  }
  const box = $('.notice', region);
  box.className = 'notice ' + (tone === 'error' ? '' : tone);
  box.setAttribute('role', tone === 'error' ? 'alert' : 'status');
  $('[data-part="noticeTitle"]', region).textContent = title ? t(title) : '';
  $('[data-part="noticeText"]', region).textContent = text ? t(text) : '';
  $('[data-part="noticeReference"]', region).textContent = reference ? t('Error reference') + ': ' + reference : '';
  const anchor = $<HTMLAnchorElement>('[data-part="noticeLink"]', region);
  anchor.textContent = link ? t(link.text) : '';
  if (link) anchor.href = link.href;
  else anchor.removeAttribute('href');
  requestAnimationFrame(() => region.classList.add('open'));
  if (tone === 'error' && state.view === screen) {
    const card = part('card');
    card.classList.remove('failed');
    void card.offsetWidth;
    card.classList.add('failed');
  }
}

export function clearNotices(screen?: string) {
  for (const region of $$('[data-part="noticeRegion"]', screen ? screenOf(screen) : state.root)) {
    region.classList.remove('open');
    setTimeout(() => {
      if (!region.classList.contains('open')) region.remove();
    }, duration('--settle'));
  }
}

export async function working<T>(button: HTMLElement, task: () => Promise<T>): Promise<T> {
  const area = button.closest('form') ?? button.closest<HTMLElement>('[data-screen]')!;
  const controls = $$<HTMLInputElement | HTMLButtonElement>('input, button', area);
  const disabled = controls.map((control) => control.disabled);
  area.classList.add('working');
  button.classList.add('busy');
  controls.forEach((control) => { control.disabled = true; });
  try {
    return await task();
  } finally {
    area.classList.remove('working');
    button.classList.remove('busy');
    controls.forEach((control, index) => { control.disabled = disabled[index]; });
  }
}

export function invalid(input: HTMLInputElement, message = 'This field is required.') {
  const field = input.closest('.field') ?? input.parentElement!;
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

export function clearInvalid(input: HTMLInputElement) {
  input.removeAttribute('aria-invalid');
  $('.field-error', input.closest('.field') ?? input.parentElement!)?.classList.remove('shown');
}
