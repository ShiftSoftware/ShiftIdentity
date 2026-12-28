import type { Context } from './context.ts';
import type { AuthOutcome, RenewSessionRequest, TokenDTO } from './generated/identity.ts';
import { IdentityAuthRoutes, IdentityV2Routes } from './generated/identity.ts';
import type { Response } from './http.ts';
import { isUnavailable, postJson, unavailable, v2 } from './http.ts';
import { withLock } from './lib/lock.ts';
import { failureName, sessionFromToken, stepName } from './protocol.ts';
import type { Session, TokenResult, Unavailable } from './types.ts';

const REFRESH = v2(IdentityV2Routes.refresh);
const OLD_REFRESH = '/' + IdentityAuthRoutes.refresh;

const TRANSIENT = new Set(['unavailable', 'attemptsExhausted']);

type RefreshAnswer =
  | { kind: 'session'; token: unknown }
  | { kind: 'refused'; reason: string }
  | { kind: 'stepOwed'; step: string }
  | { kind: 'unavailable' };

export function getToken(context: Context, options?: { renew?: boolean }): Promise<TokenResult> {
  if (context.refreshing) return context.refreshing;
  const session = context.store.read();
  if (!session) {
    context.adopt(null);
    return Promise.resolve(signInRequired('noSession'));
  }

  const now = context.now();
  const left = session.accessExpiresAt - now;
  if (left >= context.skewMs && !options?.renew) {
    // An app can save a session without telling this page.
    if (session.accessToken !== context.session.accessToken()) context.adopt(session);
    return Promise.resolve(tokenAvailable(session));
  }
  if (session.refreshExpiresAt !== null && now >= session.refreshExpiresAt) {
    if (left > 0) return Promise.resolve(tokenAvailable(session));
    context.endSession('refreshTokenExpired');
    return Promise.resolve(signInRequired('refreshTokenExpired'));
  }
  if (now < context.retryAt) {
    return Promise.resolve(left > 0 ? tokenAvailable(session) : temporarilyUnavailable(context.retryAt - now, context.lastFailure));
  }

  const refreshing = withLock(context.lockName, context.timeoutMs, () => refresh(context, session)).finally(() => {
    if (context.refreshing === refreshing) context.refreshing = null;
  });
  context.refreshing = refreshing;
  return refreshing;
}

async function refresh(context: Context, started: Session): Promise<TokenResult> {
  const session = context.store.read();
  context.adopt(session);
  if (!session) return signInRequired('signedOut');
  if (session.accessToken !== started.accessToken && session.accessExpiresAt - context.now() >= context.skewMs) return tokenAvailable(session);

  const response = await send(context, session.refreshToken);
  const current = context.store.read();
  if (current?.refreshToken === session.refreshToken) return settle(context, session, response);
  context.adopt(current);
  if (!current) return signInRequired('signedOut');
  if (current.accessExpiresAt > context.now()) return tokenAvailable(current);

  // Another tab or app replaced the session with one whose access token has run out too: renew that one, once.
  const second = await send(context, current.refreshToken);
  const latest = context.store.read();
  if (latest?.refreshToken === current.refreshToken) return settle(context, current, second);
  context.adopt(latest);
  if (!latest) return signInRequired('signedOut');
  return latest.accessExpiresAt > context.now()
    ? tokenAvailable(latest)
    : temporarilyUnavailable(context.backoffInitialMs, { kind: 'temporarilyUnavailable', cause: 'server' });
}

// Servers before 2026.12.8.1, and sessions from before v2, renew only at the old address.
async function send(context: Context, refreshToken: string): Promise<Response> {
  const generation = context.generation;
  const response = await sendV2(context, refreshToken);
  const answer = read(response);
  const unknownHere = response.status === 404 || (answer.kind === 'refused' && answer.reason === 'invalidGrant');
  if (!unknownHere || generation !== context.generation) return response;

  const old = await postJson(context, OLD_REFRESH, { refreshToken });
  if (isUnavailable(old.status)) return old;
  const session = (old.body as { entity?: TokenDTO } | null)?.entity;
  return old.status === 200 && session ? { status: 200, body: { kind: 'session', session } } : response;
}

// A server that rotates refresh tokens gives a lost answer again for only a few seconds, so the second try is at once.
async function sendV2(context: Context, refreshToken: string): Promise<Response> {
  const body: RenewSessionRequest = { refreshToken };
  const generation = context.generation;
  const response = await postJson(context, REFRESH, body, undefined, { timeoutMs: context.firstRefreshTimeoutMs });
  if (response.status !== 0 || generation !== context.generation) return response;
  return postJson(context, REFRESH, body);
}

function settle(context: Context, session: Session, response: Response): TokenResult {
  const answer = read(response);
  const now = context.now();
  if (answer.kind === 'session') {
    const renewed = sessionFromToken(answer.token, now);
    if (renewed) {
      context.failures = 0;
      context.retryAt = 0;
      context.startSession(renewed);
      return tokenAvailable(renewed);
    }
  }
  if (answer.kind === 'refused') {
    // Another sign-in cannot help an account that is disabled or deleted, and its data does not stay on the screen.
    context.endSession(answer.reason === 'accountUnavailable' ? undefined : answer.reason);
    return signInRequired(answer.reason);
  }
  if (answer.kind === 'stepOwed') {
    if (session.accessExpiresAt > now) return tokenAvailable(session);
    // The session stays saved: it works again when the account owes no step.
    context.session.end('challenge');
    context.session.update(null);
    return signInRequired('challenge', answer.step);
  }

  context.lastFailure = unavailable(response);
  context.failures += 1;
  const delay = Math.min(context.backoffMaxMs, context.backoffInitialMs * 2 ** (context.failures - 1));
  context.retryAt = now + delay;
  const left = session.accessExpiresAt - now;
  return left > 0 ? tokenAvailable(session) : temporarilyUnavailable(delay, context.lastFailure);
}

function read(response: Response): RefreshAnswer {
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

function tokenAvailable(session: Session): TokenResult {
  return { kind: 'tokenAvailable', token: session.accessToken, expiresAt: session.accessExpiresAt };
}

function signInRequired(reason: string, step?: string): TokenResult {
  return step === undefined ? { kind: 'signInRequired', reason } : { kind: 'signInRequired', reason, step };
}

function temporarilyUnavailable(delayMs: number, why: Unavailable): TokenResult {
  return { ...why, retryAfter: Math.ceil(delayMs / 1000) };
}
