import { state } from './state.ts';

// The shortest time an error stays away before the next try, so that the same error is seen to come back.
const ERROR_ABSENCE = 250;

export const $ = <T extends Element = HTMLElement>(selector: string, root: ParentNode = state.root) => root.querySelector(selector) as T;
export const $$ = <T extends Element = HTMLElement>(selector: string, root: ParentNode = state.root) => [...root.querySelectorAll<T>(selector)];
export const part = <T extends Element = HTMLElement>(name: string) => $<T>(`[data-part="${name}"]`);
export const screenOf = (name: string) => $(`[data-screen="${name}"]`);
export const formOf = (name: string) => $<HTMLFormElement>(`form[data-form="${name}"]`);

// A line does not break inside "6-digit" or "two-factor": the joiner after the hyphen has no width.
const joined = (text: string) => text.replace(/\b(\d|two)-(?=\p{L})/gu, '$1-\u2060');

export const t = (text: string, ...values: string[]) =>
  joined(state.dictionary[text] || text).replace(/\{(\d)\}/g, (_, index) => values[Number(index)] ?? '');

export function setText(name: string, text: string) {
  const element = part(name);
  if (element) element.textContent = text;
}

export function bold(name: string, template: string, ...values: string[]) {
  const element = part(name);
  if (!element) return;
  element.replaceChildren();
  for (const piece of joined(state.dictionary[template] || template).split(/(\{\d\})/)) {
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
  for (const button of $$('[data-reveal]', root)) {
    const field = button.closest('.field, label')?.querySelector('span')?.textContent ?? '';
    button.setAttribute('aria-label', (t(button.getAttribute('aria-pressed') === 'true' ? 'Hide' : 'Show') + ' ' + field).trim());
  }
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
  if (!state.view) return change();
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

const NO_WAY_BACK = ['signIn', 'working', 'result', 'consent', 'deviceEntry'];

function drawWaysOut(name: string) {
  const opened = name === 'reset' && state.home !== 'signIn';
  part('back')?.classList.toggle('shown', !NO_WAY_BACK.includes(name) && (state.trail.length > 0 || opened));
  const exit = part('exit');
  if (exit) exit.hidden = !(state.home === 'link' && ['newPassword', 'linkVerify', 'result'].includes(name) && state.result?.tone !== 'success');
}

export function show(name: string, { back = false } = {}) {
  closeLanguageMenu();
  const from = state.view;
  state.view = name;

  const card = part('card');
  const incoming = screenOf(name);
  drawWaysOut(name);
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
  /** Offers "Can't access your account?" in the panel, in place of the link at the bottom of the screen. */
  help?: boolean;
  tone?: 'error' | 'info' | 'success';
  slot?: 'error' | 'info';
}

export function notice(screen: string, { title = '', text = '', reference = '', link = null, help = false, tone = 'error', slot = 'error' }: Notice) {
  const target = $(`[data-notice="${slot}"]`, screenOf(screen));
  const template = $<HTMLTemplateElement>('template[data-template="notice"]');
  if (!target || !template) return;
  let region = $('[data-part="noticeRegion"]', target);
  if (!region) {
    region = template.content.firstElementChild!.cloneNode(true) as HTMLElement;
    target.append(region);
  }
  const box = boxOf(region);
  if (box !== region) box.className = 'notice ' + (tone === 'error' ? '' : tone);
  box.setAttribute('role', tone === 'error' ? 'alert' : 'status');
  for (const [name, value] of [['noticeTitle', title], ['noticeText', text]]) {
    const element = $(`[data-part="${name}"]`, region) as HTMLElement | null;
    if (element) element.dataset.t = value;
  }
  const label = document.createElement('span');
  label.dataset.t = 'Error reference';
  $('[data-part="noticeReference"]', region)?.replaceChildren(...(reference ? [label, ': ' + reference] : []));
  const anchor = $('[data-part="noticeLink"]', region) as HTMLAnchorElement | null;
  if (anchor) {
    anchor.dataset.t = link?.text ?? '';
    if (link) anchor.href = link.href;
    else anchor.removeAttribute('href');
  }
  const helpLink = $('[data-part="noticeHelp"]', region) as HTMLElement | null;
  if (helpLink) {
    helpLink.hidden = !help;
    if (help) part('help')?.classList.remove('open');
  }
  translateStatic(region);
  requestAnimationFrame(() => {
    region.classList.add('open');
    // The fields were switched off during the request, so the focus is gone. A touch screen keeps its keyboard closed.
    if (tone === 'error' && state.view === screen && (!document.activeElement || document.activeElement === document.body)) box.focus();
  });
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

const errorClosed = new WeakMap<Element, number>();

/** What a screen reader reads: the panel of the page's own markup, or the whole region of a host's markup. */
const boxOf = (region: HTMLElement): HTMLElement => $('.notice', region) ?? region;

/** Before the next try: the error of the last one goes away. */
export function closeErrors(screen: HTMLElement) {
  for (const region of $$('[data-part="noticeRegion"]', screen)) {
    if (boxOf(region).getAttribute('role') === 'alert') closeNotice(region);
  }
}

export function closeNotice(region: HTMLElement, refocus = false) {
  const screen = region.closest('[data-screen]')!;
  if (region.classList.contains('open') && boxOf(region).getAttribute('role') === 'alert') errorClosed.set(screen, performance.now());
  region.classList.remove('open');
  if (($('[data-part="noticeHelp"]', region) as HTMLElement | null)?.hidden === false) part('help')?.classList.add('open');
  if (refocus) {
    $('[data-part="noticeClose"]', region)?.blur();
    focusScreen(region.closest<HTMLElement>('[data-screen]')!);
  }
  setTimeout(() => {
    if (!region.classList.contains('open')) region.remove();
  }, duration('--settle'));
}

const running = new Set<() => void>();

/** The next screen is usable at once, also while the last one still waits for an answer. */
export function endWorking() {
  for (const end of [...running]) end();
}

export async function working<T>(button: HTMLElement, task: () => Promise<T>): Promise<T> {
  const screen = button.closest<HTMLElement>('[data-screen]')!;
  const area = button.closest('form') ?? screen;
  const back = part<HTMLButtonElement>('back');
  const controls = [...$$<HTMLInputElement | HTMLButtonElement>('input, button', screen), ...(back ? [back] : [])];
  const disabled = controls.map((control) => control.disabled);
  const focused = document.activeElement as HTMLElement | null;
  const { signal, left } = state;
  closeErrors(screen);
  area.classList.add('working');
  area.setAttribute('aria-busy', 'true');
  button.classList.add('busy');
  const label = $('[data-busy]', button);
  const text = label?.dataset.t;
  if (label) {
    label.dataset.t = label.dataset.busy;
    translateStatic(button);
  }
  controls.forEach((control) => { control.disabled = true; });
  const end = () => {
    if (!running.delete(end)) return false;
    area.classList.remove('working');
    area.removeAttribute('aria-busy');
    button.classList.remove('busy');
    if (label) {
      label.dataset.t = text;
      translateStatic(button);
    }
    controls.forEach((control, index) => { control.disabled = disabled[index]; });
    return true;
  };
  running.add(end);
  let result!: T;
  let unwanted = false;
  try {
    const absent = performance.now() - (errorClosed.get(screen) ?? -Infinity);
    if (absent < ERROR_ABSENCE) await new Promise((resolve) => setTimeout(resolve, ERROR_ABSENCE - absent));
    unwanted = signal.aborted || left !== state.left;
    if (!unwanted) {
      result = await task();
      const kind = (result as { kind?: string } | undefined)?.kind ?? '';
      // The person went back, or the pages are gone. After a sign-in there is a session all the same, so the page goes on.
      unwanted = signal.aborted || (left !== state.left && kind !== 'signedIn');
      if (unwanted && !signal.aborted && ['mfaRequired', 'stepRequired'].includes(kind)) void state.client.cancelStep();
    }
  } finally {
    if (end() && focused && screen.contains(focused) && document.activeElement === document.body && matchMedia('(pointer: fine)').matches) focused.focus({ preventScroll: true });
  }
  return unwanted ? new Promise<T>(() => {}) : result;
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
  input.setAttribute('aria-invalid', 'true');
  input.focus();
  if (!message) return;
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
  requestAnimationFrame(() => error.classList.add('shown'));
}

export function clearInvalid(input: HTMLInputElement) {
  input.removeAttribute('aria-invalid');
  const error = $('.field-error', input.closest('.field') ?? input.parentElement!);
  if (!error) return;
  error.classList.remove('shown');
  setTimeout(() => {
    if (error.classList.contains('shown')) return;
    error.remove();
    input.removeAttribute('aria-describedby');
  }, duration('--settle'));
}
