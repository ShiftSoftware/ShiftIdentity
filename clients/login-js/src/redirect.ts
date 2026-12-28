import type { Context } from './context.ts';
import type { AuthOutcome, ExchangeAppCodeRequest } from './generated/identity.ts';
import { IdentityV2Routes } from './generated/identity.ts';
import { isUnavailable, postJson, unavailable, v2 } from './http.ts';
import { pageAddress } from './lib/browser.ts';
import { sha512HexChallenge } from './lib/pkce.ts';
import { refused, sessionFromToken } from './protocol.ts';
import { clearSignedOut, signedOutHere } from './signed-out.ts';
import type { RedirectResult, Refused, Unavailable, User } from './types.ts';
import { returnFromWindow, windowAttempt } from './window.ts';

const AUTH_CODE_PAGE = '/Identity/Auth/AuthCode';
// After the saved verifier when the page was asked to end its session.
const ASKED = ' SignOut';

export async function signInWithPage(context: Context, options?: { returnUrl?: string }): Promise<void> {
  const returnUrl = options?.returnUrl ?? '/';
  if (typeof returnUrl !== 'string' || !returnUrl.startsWith('/') || returnUrl.startsWith('//') || returnUrl.includes('\\')) {
    throw new TypeError('LoginJS: returnUrl must be a path in your app, such as "/orders".');
  }
  requireAppId(context);
  const verifier = context.crypto.randomUUID();
  const signedOut = await signedOutHere(context);
  await context.storage.setItem(context.redirectKey, signedOut ? verifier + ASKED : verifier);
  await context.navigate(await pageSignInUrl(context, { returnUrl: returnUrl.slice(1), verifier, signedOut }));
}

/** The address of Identity's page that gives this app a code. */
export async function pageSignInUrl(context: Context, { returnUrl, verifier, signedOut }: { returnUrl: string; verifier: string; signedOut: boolean }): Promise<string> {
  const query = new URLSearchParams({ AppId: requireAppId(context), CodeChallenge: await sha512HexChallenge(context.crypto, verifier), ReturnUrl: returnUrl });
  if (signedOut) query.set('SignOut', 'true');
  return context.pageUrl + AUTH_CODE_PAGE + '?' + query;
}

export async function handleRedirect(context: Context, url?: string): Promise<RedirectResult> {
  requireAppId(context);
  const address = new URL(url ?? pageAddress());
  const attempt = windowAttempt(address.searchParams.get('ReturnUrl'));
  if (attempt !== null) return { kind: 'window', received: await returnFromWindow(attempt, address.href) };
  const code = address.searchParams.get('AuthCode');
  const pending = await context.storage.getItem(context.redirectKey);
  const asked = !!pending?.endsWith(ASKED);
  const verifier = asked ? pending!.slice(0, -ASKED.length) : pending;
  if (!code) return { kind: 'refused', reason: 'noCode' };
  if (!verifier) return { kind: 'refused', reason: 'noPendingSignIn' };

  const result = await exchangeCode(context, code, { verifier, asked });
  if (result.kind !== 'temporarilyUnavailable') await context.storage.removeItem(context.redirectKey);
  if (result.kind !== 'signedIn') return result;
  const returnUrl = '/' + (address.searchParams.get('ReturnUrl') ?? '').replace(/^[\s/\\]+/, '');
  return { ...result, returnUrl };
}

/** Exchanges the code that Identity's page gave for a session of this app. Asked: the page had to end its session first. */
export async function exchangeCode(context: Context, code: string | null, { verifier, asked }: { verifier: string; asked: boolean }): Promise<{ kind: 'signedIn'; user: User } | Refused | Unavailable> {
  if (!code) return { kind: 'refused', reason: 'noCode' };
  // This app or one that shares the sign-out has signed out since the page opened, so the code can be the previous user's.
  const signOuts = context.signOuts;
  const signedOutSince = async () => context.signOuts !== signOuts || (!asked && await signedOutHere(context));
  if (await signedOutSince()) return { kind: 'refused', reason: 'noPendingSignIn' };
  const body: ExchangeAppCodeRequest = { appId: requireAppId(context), code, codeVerifier: verifier };
  const response = await postJson(context, v2(IdentityV2Routes.appCodeToken), body);
  if (isUnavailable(response.status)) return unavailable(response);
  // A host that answers unknown addresses with a page answers a POST there with 405.
  if (response.status === 404 || response.status === 405) {
    console.error('LoginJS: Identity answered ' + response.status + ' at ' + context.identityUrl + v2(IdentityV2Routes.appCodeToken) +
      '. Upgrade the Identity host to ShiftIdentity 2026.12.8.1 or later, with its authority on, before this app.');
  }
  // Any other answer leaves the app without a session. That includes a step that the account now owes (kind
  // "challenge"): signing in through the page again asks for the step.
  const answer = response.body as AuthOutcome | null;
  const session = answer?.kind === 'session' && response.status === 200 ? sessionFromToken(answer.session, context.now()) : null;
  if (!session) return refused('invalidCode', response.body);
  if (await signedOutSince()) return { kind: 'refused', reason: 'noPendingSignIn' };

  context.startSession(session);
  await clearSignedOut(context);
  return { kind: 'signedIn', user: context.user.get()! };
}

function requireAppId(context: Context): string {
  if (!context.appId) throw new TypeError('LoginJS: sign-in through the page needs appId in create().');
  return context.appId;
}
