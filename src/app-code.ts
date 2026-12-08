import type { Context } from './context.ts';
import { field, isUnavailable, postJson, unavailable } from './http.ts';
import { refused } from './protocol.ts';
import { getToken } from './refresh.ts';
import type { AppCodeResult } from './types.ts';

const AUTH_CODE = '/api/Auth/AuthCode';

export async function createAppCode(context: Context, request: { appId: string; codeChallenge: string; returnUrl?: string }): Promise<AppCodeResult> {
  const { appId, codeChallenge, returnUrl = '' } = request ?? {};
  if (typeof appId !== 'string' || !appId || typeof codeChallenge !== 'string' || !codeChallenge || typeof returnUrl !== 'string') {
    throw new TypeError('LoginJS: createAppCode needs { appId, codeChallenge } and an optional returnUrl, as strings.');
  }
  const token = await getToken(context);
  if (token.kind !== 'tokenAvailable') return token.kind === 'signInRequired' ? token : unavailableOf(token);

  const response = await postJson(context, AUTH_CODE, { AppId: appId, CodeChallenge: codeChallenge, ReturnUrl: returnUrl },
    { Authorization: 'Bearer ' + token.token });
  if (response.status === 401) {
    context.endSession();
    return { kind: 'signInRequired', reason: 'sessionEnded' };
  }
  if (isUnavailable(response.status)) return unavailable(response);
  const entity = field(response.body, 'entity');
  const code = field(entity, 'code');
  const redirectUri = field(entity, 'redirectUri');
  if (response.status !== 200 || typeof code !== 'string' || !code || typeof redirectUri !== 'string' || !redirectUri) {
    return refused('appCodeRefused', response.body);
  }
  const query = new URLSearchParams({ AuthCode: code, ReturnUrl: returnUrl });
  return {
    kind: 'appCode',
    code,
    appId: String(field(entity, 'appId') ?? appId),
    appName: String(field(entity, 'appDisplayName') ?? appId),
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
