import type { Context } from './context.ts';
import type { AuthCodeModel, GenerateAuthCodeDTO, ShiftEntityResponse } from './generated/identity.ts';
import { IdentityAuthRoutes } from './generated/identity.ts';
import { isUnavailable, postJson, unavailable } from './http.ts';
import { pascalKeys } from './lib/casing.ts';
import { refused } from './protocol.ts';
import { getToken } from './refresh.ts';
import type { AppCodeResult } from './types.ts';

export async function createAppCode(context: Context, request: { appId: string; codeChallenge: string; returnUrl?: string }): Promise<AppCodeResult> {
  const { appId, codeChallenge, returnUrl = '' } = request ?? {};
  if (typeof appId !== 'string' || !appId || typeof codeChallenge !== 'string' || !codeChallenge || typeof returnUrl !== 'string') {
    throw new TypeError('LoginJS: createAppCode needs { appId, codeChallenge } and an optional returnUrl, as strings.');
  }
  const token = await getToken(context);
  if (token.kind !== 'tokenAvailable') return token.kind === 'signInRequired' ? token : unavailableOf(token);

  const body: GenerateAuthCodeDTO = { appId, codeChallenge, returnUrl };
  const response = await postJson(context, '/' + IdentityAuthRoutes.authCode, pascalKeys(body), { Authorization: 'Bearer ' + token.token });
  if (response.status === 401) {
    context.endSession();
    return { kind: 'signInRequired', reason: 'sessionEnded' };
  }
  if (isUnavailable(response.status)) return unavailable(response);
  const entity = (response.body as ShiftEntityResponse<AuthCodeModel> | null)?.entity;
  const code = entity?.code;
  const redirectUri = entity?.redirectUri;
  if (response.status !== 200 || typeof code !== 'string' || !code || typeof redirectUri !== 'string' || !redirectUri) {
    return refused('appCodeRefused', response.body);
  }
  const query = new URLSearchParams({ AuthCode: code, ReturnUrl: returnUrl });
  return {
    kind: 'appCode',
    code,
    appId: String(entity?.appId ?? appId),
    appName: String(entity?.appDisplayName ?? appId),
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
