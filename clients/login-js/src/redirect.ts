import type { Context } from './context.ts';
import type { AuthOutcome, ExchangeAppCodeRequest } from './generated/identity.ts';
import { IdentityV2Routes } from './generated/identity.ts';
import { isUnavailable, postJson, unavailable, v2 } from './http.ts';
import { pageAddress } from './lib/browser.ts';
import { sha512HexChallenge } from './lib/pkce.ts';
import { refused, sessionFromToken } from './protocol.ts';
import { clearSignedOut, signedOutHere } from './signed-out.ts';
import type { RedirectResult } from './types.ts';

const AUTH_CODE_PAGE = '/Identity/Auth/AuthCode';
// After the saved verifier when the page was asked to end its session.
const ASKED = ' SignOut';

export async function signInWithPage(context: Context, options?: { returnUrl?: string }): Promise<void> {
  const returnUrl = options?.returnUrl ?? '/';
  if (typeof returnUrl !== 'string' || !returnUrl.startsWith('/') || returnUrl.startsWith('//') || returnUrl.includes('\\')) {
    throw new TypeError('LoginJS: returnUrl must be a path in your app, such as "/orders".');
  }
  const appId = requireAppId(context);
  const verifier = context.crypto.randomUUID();
  const signedOut = await signedOutHere(context);
  await context.storage.setItem(context.redirectKey, signedOut ? verifier + ASKED : verifier);
  const query = new URLSearchParams({
    AppId: appId,
    CodeChallenge: await sha512HexChallenge(context.crypto, verifier),
    ReturnUrl: returnUrl.slice(1)
  });
  if (signedOut) query.set('SignOut', 'true');
  await context.navigate(context.pageUrl + AUTH_CODE_PAGE + '?' + query);
}

export async function handleRedirect(context: Context, url?: string): Promise<RedirectResult> {
  const appId = requireAppId(context);
  const address = new URL(url ?? pageAddress());
  const code = address.searchParams.get('AuthCode');
  const pending = await context.storage.getItem(context.redirectKey);
  const asked = !!pending?.endsWith(ASKED);
  const verifier = asked ? pending!.slice(0, -ASKED.length) : pending;
  if (!code) return { kind: 'refused', reason: 'noCode' };
  if (!verifier) return { kind: 'refused', reason: 'noPendingSignIn' };
  // Another app that shares the sign-out has signed out since the page opened, so the code can be the previous user's.
  if (!asked && await signedOutHere(context)) {
    await context.storage.removeItem(context.redirectKey);
    return { kind: 'refused', reason: 'noPendingSignIn' };
  }

  const body: ExchangeAppCodeRequest = { appId, code, codeVerifier: verifier };
  const response = await postJson(context, v2(IdentityV2Routes.appCodeToken), body);
  if (isUnavailable(response.status)) return unavailable(response);
  await context.storage.removeItem(context.redirectKey);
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

  context.startSession(session);
  await clearSignedOut(context);
  const returnUrl = '/' + (address.searchParams.get('ReturnUrl') ?? '').replace(/^[\s/\\]+/, '');
  return { kind: 'signedIn', user: context.user.get()!, returnUrl };
}

function requireAppId(context: Context): string {
  if (!context.appId) throw new TypeError('LoginJS: sign-in through the page needs appId in create().');
  return context.appId;
}
