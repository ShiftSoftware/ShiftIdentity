import type { Context } from './context.ts';
import type {
  AuthOutcome, RefreshDTO, RenewSessionRequest, ShiftEntityResponse, TokenDTO
} from './generated/identity.ts';
import { IdentityAuthRoutes, IdentityV2Routes } from './generated/identity.ts';
import type { Response } from './http.ts';
import { isUnavailable, postJson, unavailable, v2 } from './http.ts';
import { failureName, sessionFromToken, stepName } from './protocol.ts';
import type { Session, TokenResult, Unavailable } from './types.ts';

const REFRESH_ROUTES = { v2: v2(IdentityV2Routes.refresh), app: '/' + IdentityAuthRoutes.refresh };

const TRANSIENT = new Set(['unavailable', 'attemptsExhausted']);

type RefreshAnswer =
  | { kind: 'session'; token: unknown }
  | { kind: 'refused'; reason: string }
  | { kind: 'stepOwed'; step: string }
  | { kind: 'unavailable' };

export function getToken(context: Context): Promise<TokenResult> {
  if (context.refreshing) return context.refreshing;
  const session = context.store.read();
  if (!session) return Promise.resolve(signInRequired('noSession'));

  const now = context.now();
  const left = session.accessExpiresAt - now;
  if (left >= context.skewMs) return Promise.resolve(tokenAvailable(session));
  if (session.refreshExpiresAt !== null && now >= session.refreshExpiresAt) {
    if (left > 0) return Promise.resolve(tokenAvailable(session));
    context.endSession();
    return Promise.resolve(signInRequired('refreshTokenExpired'));
  }
  if (now < context.retryAt) {
    return Promise.resolve(left > 0 ? tokenAvailable(session) : temporarilyUnavailable(context.retryAt - now, context.lastFailure));
  }

  const refreshing = refresh(context, session).finally(() => {
    if (context.refreshing === refreshing) context.refreshing = null;
  });
  context.refreshing = refreshing;
  return refreshing;
}

async function refresh(context: Context, session: Session): Promise<TokenResult> {
  const generation = context.generation;
  const body: RenewSessionRequest & RefreshDTO = { refreshToken: session.refreshToken };
  const response = await postJson(context, REFRESH_ROUTES[session.source] ?? REFRESH_ROUTES.v2, body);
  const current = context.store.read();
  if (generation !== context.generation || current?.refreshToken !== session.refreshToken) {
    context.user.update(current);
    return current ? tokenAvailable(current) : signInRequired('signedOut');
  }

  const answer = session.source === 'app' ? readLegacy(response) : readV2(response);
  const now = context.now();
  if (answer.kind === 'session') {
    const renewed = sessionFromToken(answer.token, now, session.source);
    if (renewed) {
      context.failures = 0;
      context.retryAt = 0;
      context.startSession(renewed);
      return tokenAvailable(renewed);
    }
  }
  if (answer.kind === 'refused') {
    context.endSession();
    return signInRequired(answer.reason);
  }
  if (answer.kind === 'stepOwed') {
    return session.accessExpiresAt - now > 0 ? tokenAvailable(session) : signInRequired('challenge', answer.step);
  }

  context.lastFailure = unavailable(response);
  context.failures += 1;
  const delay = Math.min(context.backoffMaxMs, context.backoffInitialMs * 2 ** (context.failures - 1));
  context.retryAt = now + delay;
  const left = session.accessExpiresAt - now;
  return left > 0 ? tokenAvailable(session) : temporarilyUnavailable(delay, context.lastFailure);
}

function readV2(response: Response): RefreshAnswer {
  if (isUnavailable(response.status)) return { kind: 'unavailable' };
  const body = response.body as AuthOutcome | null;
  if (body?.kind === 'session' && response.status === 200) return { kind: 'session', token: body.session };
  if (body?.kind === 'refused') {
    const reason = failureName(body.code);
    return TRANSIENT.has(reason) ? { kind: 'unavailable' } : { kind: 'refused', reason };
  }
  if (body?.kind === 'challenge') return { kind: 'stepOwed', step: stepName(body.challenge?.step) };
  return { kind: 'unavailable' };
}

function readLegacy(response: Response): RefreshAnswer {
  if (isUnavailable(response.status)) return { kind: 'unavailable' };
  if (response.status === 200) return { kind: 'session', token: (response.body as ShiftEntityResponse<TokenDTO> | null)?.entity };
  if (response.status === 400 || response.status === 401) return { kind: 'refused', reason: 'invalidGrant' };
  return { kind: 'unavailable' };
}

function tokenAvailable(session: Session): TokenResult {
  return { kind: 'tokenAvailable', token: session.accessToken, expiresAt: session.accessExpiresAt };
}

function signInRequired(reason: string, step?: string): TokenResult {
  return step === undefined ? { kind: 'signInRequired', reason } : { kind: 'signInRequired', reason, step };
}

function temporarilyUnavailable(delayMs: number, why: Unavailable): TokenResult {
  return { ...why, retryAfter: Math.ceil(delayMs / 1000) };
}
