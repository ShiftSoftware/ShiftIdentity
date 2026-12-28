import type { Context } from './context.ts';
import { pageAddress } from './lib/browser.ts';
import { exchangeCode, pageSignInUrl } from './redirect.ts';
import { getToken } from './refresh.ts';
import { signedOutHere } from './signed-out.ts';
import type { WindowResult } from './types.ts';

// The window returns to the app's own address with this path, and its last part says which call opened it.
const RETURN_PATH = 'login-js-window/';
// Microsoft's page can cut the link between the two windows, and then neither can see the other. Pages of one address can
// still send messages to each other.
const CHANNEL = 'login-js-window';
const ANSWER_MS = 3000;

type Message = { kind: 'returned'; attempt: string; code: string | null } | { kind: 'received'; attempt: string };

export interface WindowAttempt {
  cancel(): void;
}

/** The part of a return address that names the window's attempt, or null when no window opened the page. */
export function windowAttempt(returnUrl: string | null | undefined): string | null {
  const path = (returnUrl ?? '').replace(/^\/+/, '');
  return path.startsWith(RETURN_PATH) ? path.slice(RETURN_PATH.length) : null;
}

export function signInWithWindow(context: Context, options?: { loginUrl?: string }): Promise<WindowResult> {
  // First of all, while the browser still knows that the user has just clicked.
  const opened = context.openWindow();
  context.windowAttempt?.cancel();
  if (!opened) return Promise.resolve({ kind: 'blocked' });

  const attempt = context.crypto.randomUUID();
  const verifier = context.crypto.randomUUID();
  const channel = new BroadcastChannel(CHANNEL);
  let asked = false;
  return new Promise<WindowResult>((resolve, reject) => {
    const current: WindowAttempt = { cancel: () => finish({ kind: 'cancelled' }) };
    const stop = () => {
      channel.close();
      if (context.windowAttempt === current) context.windowAttempt = null;
    };
    const finish = (result: WindowResult) => {
      stop();
      resolve(result);
    };
    context.windowAttempt = current;

    channel.onmessage = ({ data }: MessageEvent<Message>) => {
      if (data?.kind !== 'returned' || data.attempt !== attempt) return;
      // Only this page knows the verifier, so the code is of no use to any other page that hears the message.
      channel.postMessage({ kind: 'received', attempt } satisfies Message);
      stop();
      (options?.loginUrl ? sharedSession(context) : exchangeCode(context, data.code, { verifier, asked })).then(resolve, reject);
    };

    void (async () => {
      const returnUrl = RETURN_PATH + attempt;
      asked = await signedOutHere(context);
      opened.location.href = options?.loginUrl
        ? options.loginUrl + '?' + new URLSearchParams({ ReturnUrl: returnUrl })
        : await pageSignInUrl(context, { returnUrl, verifier, signedOut: asked });
    })().catch((error) => {
      stop();
      reject(error);
    });
  });
}

// Identity's own app and its sign-in page have one address and one session, so the page has saved it already.
async function sharedSession(context: Context): Promise<WindowResult> {
  context.adopt(context.store.read());
  const token = await getToken(context);
  const user = context.user.get();
  if (token.kind === 'tokenAvailable' && user) return { kind: 'signedIn', user };
  if (token.kind !== 'temporarilyUnavailable') return { kind: 'refused', reason: 'noSession' };
  const { retryAfter: _, ...unavailable } = token;
  return unavailable;
}

/** Runs in the window: tells the page that opened it, and closes. False when no page answered. */
export async function returnFromWindow(attempt: string, address: string = pageAddress()): Promise<boolean> {
  const channel = new BroadcastChannel(CHANNEL);
  const received = await new Promise<boolean>((resolve) => {
    const timer = setTimeout(() => resolve(false), ANSWER_MS);
    channel.onmessage = ({ data }: MessageEvent<Message>) => {
      if (data?.kind !== 'received' || data.attempt !== attempt) return;
      clearTimeout(timer);
      resolve(true);
    };
    channel.postMessage({ kind: 'returned', attempt, code: new URL(address).searchParams.get('AuthCode') } satisfies Message);
  });
  channel.close();
  if (received) globalThis.close?.();
  return received;
}
