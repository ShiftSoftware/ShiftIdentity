import type { Context } from './context.ts';
import { getToken } from './refresh.ts';
import type { TokenResult } from './types.ts';

export class TokenError extends Error {
  readonly result: Exclude<TokenResult, { kind: 'tokenAvailable' }>;

  constructor(result: Exclude<TokenResult, { kind: 'tokenAvailable' }>) {
    super(result.kind === 'signInRequired' ? 'LoginJS: sign-in required (' + result.reason + ').' : 'LoginJS: Identity is unavailable.');
    this.name = 'TokenError';
    this.result = result;
  }
}

export async function authFetch(context: Context, input: RequestInfo | URL, init?: RequestInit): Promise<Response> {
  const request = new Request(input, init);
  const retry = request.clone();
  const token = await getToken(context);
  if (token.kind !== 'tokenAvailable') throw new TokenError(token);

  const response = await context.fetch(withToken(request, token.token));
  if (response.status !== 401) return response;

  // The API no longer takes this token (its security version changed, or it was revoked): renew once and try again.
  const renewed = await getToken(context, { renew: true });
  if (renewed.kind !== 'tokenAvailable' || renewed.token === token.token) return response;
  return context.fetch(withToken(retry, renewed.token));
}

function withToken(request: Request, token: string): Request {
  request.headers.set('Authorization', 'Bearer ' + token);
  return request;
}
