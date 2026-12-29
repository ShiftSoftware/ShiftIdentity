import { state } from './state.ts';
import { refreshText } from './texts.ts';
import { $$, clearNotices, drawCode, endWorking, formOf, notice, part, screenOf, show, translateStatic } from './ui.ts';

// A place is a screen that a person can go back from. On a page of its own, every place is an entry of the browser's
// history, so the browser's Back, Forward and reload do what the arrow does. In an app, the pages keep the list themselves.

/** Screens that need nothing but themselves, so they can open again after Forward or a reload. */
const HELP = ['access', 'reset', 'verification', 'recovery'];
/** Steps of one sign-in. They share one entry: the step before is over, and going back leaves the sign-in. */
const STEPS = ['mfa', 'password', 'newPassword', 'enroll', 'verifyStep'];
const CANCEL_NOT_CONFIRMED = 'Cancellation could not be confirmed. Sign in again to check whether the security change completed.';

/** Found by their names, because a host's own markup can have other classes. */
const SECRETS = 'input[name="password"], input[name="confirm"], form:is([data-form="mfa"], [data-form="enroll"], [data-form="recovery"]) input[name="code"]';

interface Entry {
  authPlace?: string;
  authTrail?: string[];
}

/** Asking for a reset and asking for a verification share one screen. */
const viewOf = (place: string) => place === 'verification' ? 'reset' : place;

function present(place: string, back = false) {
  if (place === 'reset' || place === 'verification') {
    state.emailMode = place === 'reset' ? 'reset' : 'verify';
    refreshText();
    return show(viewOf(place), { back });
  }
  if (place === 'recovery') {
    const form = formOf('recovery');
    if (form && !form.username.value) form.username.value = state.username || formOf('signIn')?.username.value.trim() || '';
  }
  show(place, { back });
}

/** The first place of the page. */
export function startAt(place: string, { back = false, hidden = false } = {}) {
  if (state.view) leave();
  state.home = state.place = place;
  state.trail = [];
  state.finished = false;
  if (!hidden) present(place, back);
}

/** A reload stays on the help screen it was on. An older address names it. */
export function reopen(): boolean {
  const before = (state.app ? null : history.state) as Entry | null;
  const place = [before?.authPlace, state.query.get('view')].find((name) => HELP.includes(name!));
  if (!place) return false;
  startAt('signIn', { hidden: true });
  open(place, { trail: place === before?.authPlace ? before.authTrail : undefined });
  return true;
}

/** Goes on to a place, from which Back leads here. */
export function open(place: string, { address, trail }: { address?: string; trail?: string[] } = {}) {
  const sameEntry = trail !== undefined || state.place === place || (STEPS.includes(place) && STEPS.includes(state.place));
  state.trail = trail ?? (sameEntry ? state.trail : [...state.trail, state.place]);
  if (STEPS.includes(state.place) && !STEPS.includes(place)) forgetSecrets();
  state.place = place;
  if (!state.app) history[sameEntry ? 'replaceState' : 'pushState']({ authPlace: place, authTrail: state.trail } satisfies Entry, '', address);
  present(place);
}

export function goBack() {
  if (state.app) go(state.trail.at(-1) ?? state.home, state.trail.slice(0, -1));
  else if (!state.goingBack) {
    state.goingBack = true;
    history.back();
  }
}

export function listenToHistory(placeOf: Record<string, (place: string | undefined) => string | null>) {
  addEventListener('popstate', () => {
    state.goingBack = false;
    if (state.finished) return;
    const { authPlace, authTrail = [] } = (history.state ?? {}) as Entry;
    const place = placeOf[state.route] ? placeOf[state.route](authPlace) : authPlace ?? state.home;
    if (place) go(place, authTrail);
    else state.trail = authTrail;
  }, { signal: state.signal });
}

function go(place: string, trail: string[]) {
  const back = trail.length < state.trail.length;
  // A step cannot open again: going back ended it.
  const target = STEPS.includes(place) ? state.home : place;
  const here = target === state.place && state.view === viewOf(target);
  if (!here && screenOf(viewOf(target))) {
    leave();
    state.place = target;
    state.trail = trail;
    present(target, back);
  }
  state.trail = trail;
}

/** Back to the sign-in form, from any place behind it. */
export function showFirst() {
  if (state.view !== state.home) leave();
  state.finished = false;
  returnToFirst();
  present(state.home, true);
}

/** The entries of the places after the first one are left, so that Back does not stop at them. */
export function returnToFirst() {
  const depth = state.trail.length;
  state.trail = [];
  state.place = state.home;
  if (!state.app && depth) history.go(-depth);
}

function leave() {
  state.left += 1;
  endWorking();
  clearNotices();
  forgetSecrets();
  // The recovery opens from a step too, and the step is then still open on the server.
  const changes = [state.place, ...state.trail].some((place) => place === 'newPassword' || place === 'enroll');
  void state.client?.cancelStep().then((confirmed) => {
    if (confirmed === false && changes && state.view === 'signIn') notice('signIn', { text: CANCEL_NOT_CONFIRMED, tone: 'info', slot: 'info' });
  });
}

/** Empties the passwords and codes, and takes the key of a new authenticator off the page. */
export function forgetSecrets() {
  for (const input of $$<HTMLInputElement>(SECRETS)) {
    input.value = '';
    delete input.dataset.sent;
    if (input.dataset.code) drawCode(input);
  }
  for (const button of $$('[data-reveal][aria-pressed="true"]')) {
    button.setAttribute('aria-pressed', 'false');
    const input = button.parentElement!.querySelector('input');
    if (input) input.type = 'password';
    translateStatic(button.parentElement!);
  }
  const strength = part('strength');
  if (strength) strength.dataset.level = '0';
  part('qr')?.replaceChildren();
  const key = part('setupKey');
  if (!key) return;
  key.textContent = '';
  delete key.dataset.key;
}
