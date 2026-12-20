import { create } from './login-js/dist/index.js';

const REDIRECT_KEY = 'loginjs.session.redirect';
// Where the Blazor client kept the verifier of a sign-in through the page before it moved to Login JS.
const BLAZOR_VERIFIER_KEY = 'code-verifier';

let client = null;

export function start(options) {
  if (client) return;
  client = create({
    identityUrl: options.identityUrl,
    pageUrl: options.pageUrl,
    appId: options.appId,
    ...(options.cookieDomain ? { cookieDomain: options.cookieDomain } : {}),
    ...(options.everySeconds ? { refresh: { everySeconds: options.everySeconds } } : {}),
    navigate: (url) => location.assign(options.noNeedAuthCode ? withNoNeedAuthCode(url) : url)
  });
}

export async function getToken(renew) {
  const result = await client.getToken(renew ? { renew: true } : undefined);
  return { kind: result.kind, reason: result.reason ?? null };
}

export function signInWithPage(returnUrl) {
  return client.signInWithPage({ returnUrl });
}

export async function handleRedirect() {
  const earlier = localStorage.getItem(BLAZOR_VERIFIER_KEY);
  if (earlier && !localStorage.getItem(REDIRECT_KEY)) localStorage.setItem(REDIRECT_KEY, earlier);
  const result = await client.handleRedirect();
  localStorage.removeItem(BLAZOR_VERIFIER_KEY);
  return { kind: result.kind, returnUrl: result.returnUrl ?? null };
}

export function signOut() {
  return client.signOut();
}

const listeners = new Map();

export function subscribe(id, listener) {
  listeners.set(id, client.onUserChange(listener, 'UserChanged'));
}

export function unsubscribe(id) {
  listeners.get(id)?.();
  listeners.delete(id);
}

function withNoNeedAuthCode(url) {
  const address = new URL(url);
  address.searchParams.set('NoNeedAuthCode', 'true');
  return address.href;
}
