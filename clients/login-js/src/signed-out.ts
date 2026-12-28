import type { Context } from './context.ts';
import { readCookie } from './lib/cookie.ts';

// Identity's page keeps a session of its own, which an app cannot end from its own address. signOut leaves this marker,
// and the next signInWithPage tells the page to end that session. It stays until a sign-in through the page is done, so
// a page that did not load does not leave the user signed in there. Apps that share the refresh cookie share the marker
// too: any of them may be the next to open the page.
const COOKIE = 'identity-sign-out';
const COOKIE_SECONDS = 30 * 24 * 60 * 60;

const cookie = (domain: string, value: string, seconds: number) => {
  document.cookie = COOKIE + '=' + value + ';max-age=' + seconds + ';domain=' + domain + ';path=/';
};

// Storage can refuse, now or later. That must not stop a sign-out or a sign-in.
async function attempt(action: () => unknown): Promise<void> {
  try {
    await action();
  } catch {}
}

export function markSignedOut(context: Context): Promise<void> {
  if (!context.appId) return Promise.resolve();
  return attempt(() => context.cookieDomain
    ? cookie(context.cookieDomain, 'true', COOKIE_SECONDS)
    : context.storage.setItem(context.signedOutKey, 'true'));
}

// Not while there is a shared session: another app has signed in since, and Identity's session may be that user's.
export async function signedOutHere(context: Context): Promise<boolean> {
  if (context.cookieDomain && context.store.read()) return false;
  return !!(context.cookieDomain ? readCookie(COOKIE) : await context.storage.getItem(context.signedOutKey));
}

/** Whether one of the apps that share the refresh cookie has signed out, and nobody has signed in through the page since. */
export function sharedSignOut(): boolean {
  return !!readCookie(COOKIE);
}

export function clearSignedOut(context: Context): Promise<void> {
  return attempt(() => context.cookieDomain
    ? cookie(context.cookieDomain, '', 0)
    : context.storage.removeItem(context.signedOutKey));
}
