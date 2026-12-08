import type { Context } from './context.ts';
import type { AuthOutcome, ExchangeAppCodeRequest } from './generated/identity.ts';
import { IdentityV2Routes } from './generated/identity.ts';
import { isUnavailable, postJson, unavailable, v2 } from './http.ts';
import { createGuidVerifier, sha512HexChallenge } from './lib/pkce.ts';
import { refused, sessionFromToken } from './protocol.ts';
import type { RedirectResult } from './types.ts';

const AUTH_CODE_PAGE = '/Identity/Auth/AuthCode';

export async function signInWithPage(context: Context, options?: { returnUrl?: string }): Promise<void> {
  const returnUrl = options?.returnUrl ?? '/';
  if (typeof returnUrl !== 'string' || !returnUrl.startsWith('/') || returnUrl.startsWith('//') || returnUrl.includes('\\')) {
    throw new TypeError('LoginJS: returnUrl must be a path in your app, such as "/orders".');
  }
  const appId = requireAppId(context);
  const verifier = createGuidVerifier();
  context.storage.setItem(context.redirectKey, verifier);
  const query = new URLSearchParams({
    AppId: appId,
    CodeChallenge: await sha512HexChallenge(verifier),
    ReturnUrl: returnUrl.slice(1)
  });
  context.navigate(context.pageUrl + AUTH_CODE_PAGE + '?' + query);
}

export async function handleRedirect(context: Context, url?: string): Promise<RedirectResult> {
  const appId = requireAppId(context);
  const address = new URL(url ?? globalThis.location.href);
  const code = address.searchParams.get('AuthCode');
  const verifier = context.storage.getItem(context.redirectKey);
  if (!code) return { kind: 'refused', reason: 'noCode' };
  if (!verifier) return { kind: 'refused', reason: 'noPendingSignIn' };

  const body: ExchangeAppCodeRequest = { appId, code, codeVerifier: verifier };
  const response = await postJson(context, v2(IdentityV2Routes.appCodeToken), body);
  if (isUnavailable(response.status)) return unavailable(response);
  context.storage.removeItem(context.redirectKey);
  // Any other answer leaves the app without a session. That includes a step that the account now owes (kind
  // "challenge"): signing in through the page again asks for the step.
  const answer = response.body as AuthOutcome | null;
  const session = answer?.kind === 'session' && response.status === 200 ? sessionFromToken(answer.session, context.now()) : null;
  if (!session) return refused('invalidCode', response.body);

  context.startSession(session);
  const returnUrl = '/' + (address.searchParams.get('ReturnUrl') ?? '').replace(/^\/+/, '');
  return { kind: 'signedIn', user: context.user.get()!, returnUrl };
}

function requireAppId(context: Context): string {
  if (!context.appId) throw new TypeError('LoginJS: sign-in through the page needs appId in create().');
  return context.appId;
}
