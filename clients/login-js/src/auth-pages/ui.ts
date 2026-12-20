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
  for (const error of $$('.field-error', root)) error.title = error.textContent!;
  for (const button of $$('[data-reveal]', root)) button.setAttribute('aria-label', t(button.getAttribute('aria-pressed') === 'true' ? 'Hide' : 'Show'));
}

function duration(name: string) {
  const value = getComputedStyle(state.host).getPropertyValue(name).trim();
  const number = parseFloat(value);
  if (Number.isNaN(number)) return 0;
  return value.endsWith('ms') ? number : number * 1000;
}

export function closeLanguageMenu() {
  if (part('languageMenu')?.contains(document.activeElement)) part('languageButton')?.focus();
  part('language')?.classList.remove('open');
  part('languageButton')?.setAttribute('aria-expanded', 'false');
}

let slideTimer = 0;
let heightTimer = 0;

export function easeHeight(change: () => void) {
  const viewport = part('viewport');
  viewport.style.height = viewport.offsetHeight + 'px';
  change();
  const follow = () => { viewport.style.height = screenOf(state.view!).offsetHeight + 'px'; };
  const settle = () => {
    if (Math.abs(viewport.offsetHeight - screenOf(state.view!).offsetHeight) <= 1) {
      viewport.style.height = '';
      return;
    }
    follow();
    heightTimer = window.setTimeout(settle, duration('--slide') + 40);
  };
  requestAnimationFrame(follow);
  clearTimeout(heightTimer);
  heightTimer = window.setTimeout(settle, duration('--slide') + 40);
}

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

  const outgoing = from ? screenOf(from) : null;
  if (outgoing === incoming) return focusScreen(incoming);
  if (!outgoing) {
    for (const screen of $$('[data-screen]')) screen.inert = screen !== incoming;
    incoming.classList.add('current');
    card.classList.add('ready');
    return focusScreen(incoming);
  }

  const direction = [name, from].includes('working') ? ['fading'] : back ? ['backward'] : [];
  easeHeight(() => {
    for (const screen of $$('[data-screen]')) {
      screen.classList.remove('current', 'entering', 'leaving', 'backward', 'fading');
      screen.inert = screen !== incoming;
    }
    outgoing.classList.add('leaving', ...direction);
    incoming.classList.add('current', 'entering', ...direction);
  });
  clearTimeout(slideTimer);
  slideTimer = window.setTimeout(() => {
    outgoing.classList.remove('leaving', 'backward', 'fading');
    incoming.classList.remove('entering', 'backward', 'fading');
    focusScreen(incoming);
  }, duration('--slide') + 40);
  $('h1', incoming)?.focus({ preventScroll: true });
}

// Only a screen at rest focuses its field: password managers place their popup where the field is at that moment.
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
  $('[data-part="noticeTitle"]', region).dataset.t = title;
  $('[data-part="noticeText"]', region).dataset.t = text;
  const label = document.createElement('span');
  label.dataset.t = 'Error reference';
  $('[data-part="noticeReference"]', region).replaceChildren(...(reference ? [label, ': ' + reference] : []));
  const anchor = $<HTMLAnchorElement>('[data-part="noticeLink"]', region);
  anchor.dataset.t = link?.text ?? '';
  if (link) anchor.href = link.href;
  else anchor.removeAttribute('href');
  translateStatic(region);
  requestAnimationFrame(() => region.classList.add('open'));
  if (tone === 'error' && state.view === screen) {
    const card = part('card');
    card.classList.remove('failed');
    void card.offsetWidth;
    card.classList.add('failed');
  }
}

export function clearNotices(screen?: string) {
  for (const region of $$('[data-part="noticeRegion"]', screen ? screenOf(screen) : state.root)) closeNotice(region);
}

export function closeNotice(region: HTMLElement, refocus = false) {
  region.classList.remove('open');
  if (refocus) {
    $('[data-part="noticeClose"]', region)?.blur();
    focusScreen(region.closest<HTMLElement>('[data-screen]')!);
  }
  setTimeout(() => {
    if (!region.classList.contains('open')) region.remove();
  }, duration('--settle'));
}

export async function working<T>(button: HTMLElement, task: () => Promise<T>): Promise<T> {
  const screen = button.closest<HTMLElement>('[data-screen]')!;
  const area = button.closest('form') ?? screen;
  const controls = $$<HTMLInputElement | HTMLButtonElement>('input, button', screen);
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

export function drawCode(input: HTMLInputElement) {
  const cells = $('.cells', input.parentElement!);
  if (!cells) return;
  const count = Math.max(6, input.value.length);
  while (cells.childElementCount < count) cells.append(document.createElement('i'));
  while (cells.childElementCount > count) cells.lastElementChild!.remove();
  let added = 0;
  [...cells.children].forEach((cell, index) => {
    const digit = input.value[index] ?? '';
    cell.classList.toggle('next', index === Math.min(input.value.length, count - 1));
    if (cell.textContent === digit) return;
    cell.replaceChildren();
    if (!digit) return;
    const shown = document.createElement('b');
    shown.textContent = digit;
    shown.style.animationDelay = added++ * 45 + 'ms';
    cell.append(shown);
  });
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
  error.dataset.t = message;
  translateStatic(field);
  input.setAttribute('aria-invalid', 'true');
  requestAnimationFrame(() => error.classList.add('shown'));
  input.focus();
}

export function clearInvalid(input: HTMLInputElement) {
  input.removeAttribute('aria-invalid');
  $('.field-error', input.closest('.field') ?? input.parentElement!)?.classList.remove('shown');
}
