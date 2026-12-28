import type { Context } from './context.ts';
import type { AuthOutcome, CreateAppCodeRequest } from './generated/identity.ts';
import { IdentityV2Routes } from './generated/identity.ts';
import { isUnavailable, postJson, unavailable, v2 } from './http.ts';
import { failureName, refused, stepName } from './protocol.ts';
import { getToken } from './refresh.ts';
import type { AppCodeResult } from './types.ts';

// These refusals mean that Identity's session can no longer create a code: the token is not valid, or the account is
// disabled or deleted. A conflict (staleOperation) is not one of them: it also comes for an unknown app, and signing in
// again would only bring the user back to the same answer.
const SESSION_ENDED = new Set(['invalidGrant', 'accountUnavailable']);

export async function createAppCode(context: Context, request: { appId: string; codeChallenge: string; returnUrl?: string }): Promise<AppCodeResult> {
  const { appId, codeChallenge, returnUrl = '' } = request ?? {};
  if (typeof appId !== 'string' || !appId || typeof codeChallenge !== 'string' || !codeChallenge || typeof returnUrl !== 'string') {
    throw new TypeError('LoginJS: createAppCode needs { appId, codeChallenge } and an optional returnUrl, as strings.');
  }
  const token = await getToken(context);
  if (token.kind !== 'tokenAvailable') return token.kind === 'signInRequired' ? token : unavailableOf(token);

  const body: CreateAppCodeRequest = { appId, codeChallenge, returnUrl };
  const response = await postJson(context, v2(IdentityV2Routes.appCode), body, { Authorization: 'Bearer ' + token.token });
  if (isUnavailable(response.status)) return unavailable(response);
  const answer = response.body as AuthOutcome | null;
  // The account owes a step, such as a password change. Only the sign-in can take it, so the session ends here.
  if (answer?.kind === 'challenge') {
    context.endSession('challenge');
    return { kind: 'signInRequired', reason: 'challenge', step: stepName(answer.challenge?.step) };
  }
  if (answer?.kind === 'refused' && SESSION_ENDED.has(failureName(answer.code))) {
    context.endSession(failureName(answer.code) === 'accountUnavailable' ? undefined : 'sessionEnded');
    return { kind: 'signInRequired', reason: 'sessionEnded' };
  }
  const issued = answer?.kind === 'appCode' && response.status === 200 ? answer : null;
  const code = issued?.code;
  const redirectUri = issued?.redirectUri;
  if (typeof code !== 'string' || !code || typeof redirectUri !== 'string' || !redirectUri) {
    return refused('appCodeRefused', response.body);
  }
  const query = new URLSearchParams({ AuthCode: code, ReturnUrl: returnUrl });
  return {
    kind: 'appCode',
    code,
    appId: String(issued?.appId ?? appId),
    appName: String(issued?.appDisplayName ?? appId),
    redirectUri,
    returnUrl,
    callbackUrl: redirectUri.replace(/\/+$/, '') + '/Auth/Token?' + query
  };
}

function unavailableOf(token: { cause: 'network' | 'timeout' | 'server'; status?: number }): AppCodeResult {
  return token.status === undefined
    ? { kind: 'temporarilyUnavailable', cause: token.cause }
    : { kind: 'temporarilyUnavailable', cause: token.cause, status: token.status };
}
