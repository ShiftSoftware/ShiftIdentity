import type { Context, Pending } from './context.ts';
import { type Response, field, isUnavailable, postJson, unavailable } from './http.ts';
import { createVerifier, sha256Challenge } from './pkce.ts';
import { failureName, purposeName, refused, sessionFromToken, stepName } from './protocol.ts';
import type { AuthenticatorSetup, Changes, SignInResult } from './types.ts';

const V2 = '/api/identity/v2/';
const KEEPS_PENDING = new Set(['invalidProof', 'invalidNewPassword']);

export async function signIn(context: Context, credentials: { username: string; password: string }): Promise<SignInResult> {
  const { username, password } = credentials ?? {};
  if (typeof username !== 'string' || typeof password !== 'string') {
    throw new TypeError('LoginJS: signIn needs { username, password } as strings.');
  }
  return start(context, 'login', (codeChallenge) => ({ username: username.trim(), password, codeChallenge }));
}

export async function recoverAuthenticator(context: Context, details: { username: string; password: string; recoveryCode: string }): Promise<SignInResult> {
  const { username, password, recoveryCode } = details ?? {};
  if (typeof username !== 'string' || typeof password !== 'string' || typeof recoveryCode !== 'string') {
    throw new TypeError('LoginJS: recoverAuthenticator needs { username, password, recoveryCode } as strings.');
  }
  return start(context, 'mfa/recover', (codeChallenge) =>
    ({ username: username.trim(), currentPassword: password, recoveryCode: recoveryCode.trim(), codeChallenge }));
}

export function completeMfa(context: Context, code: string): Promise<SignInResult> {
  if (typeof code !== 'string') throw new TypeError('LoginJS: completeMfa needs the code as a string.');
  const route = ({ passwordChange: 'password-change/mfa', mfaReplacement: 'mfa/existing' } as Record<string, string>)[context.pending?.purpose ?? ''] ?? 'login/mfa';
  return proceed(context, 'existingMfa', route, (codeVerifier) => ({ code: code.trim(), codeVerifier }));
}

export function confirmPassword(context: Context, password: string): Promise<SignInResult> {
  if (typeof password !== 'string') throw new TypeError('LoginJS: confirmPassword needs the password as a string.');
  const route = context.pending?.purpose === 'mfaEnrollment' ? 'mfa/password' : 'password-change/password';
  return proceed(context, 'password', route, (codeVerifier) => ({ currentPassword: password, codeVerifier }));
}

export function changePassword(context: Context, newPassword: string): Promise<SignInResult> {
  if (typeof newPassword !== 'string') throw new TypeError('LoginJS: changePassword needs the new password as a string.');
  return proceed(context, 'passwordChange', 'password-change/complete', (codeVerifier) => ({ newPassword, codeVerifier }));
}

export function confirmAuthenticator(context: Context, code: string): Promise<SignInResult> {
  if (typeof code !== 'string') throw new TypeError('LoginJS: confirmAuthenticator needs the code as a string.');
  return proceed(context, 'mfaEnrollment', 'mfa/confirm', (codeVerifier) => ({ code: code.trim(), codeVerifier }));
}

export async function cancelStep(context: Context): Promise<void> {
  const pending = context.pending;
  context.pending = null;
  if (pending) await postJson(context, V2 + 'operations/cancel', { codeVerifier: pending.verifier }, { Authorization: 'Operation ' + pending.handle });
}

export async function continueWith(context: Context, route: string, body: unknown, verifier: string): Promise<SignInResult> {
  void cancelStep(context);
  return interpret(context, await postJson(context, V2 + route, body), verifier);
}

async function start(context: Context, route: string, body: (codeChallenge: string) => unknown): Promise<SignInResult> {
  void cancelStep(context);
  const verifier = createVerifier();
  return interpret(context, await postJson(context, V2 + route, body(await sha256Challenge(verifier))), verifier);
}

async function proceed(context: Context, step: string, route: string, body: (codeVerifier: string) => unknown): Promise<SignInResult> {
  const pending = context.pending;
  if (!pending || pending.step !== step) return { kind: 'refused', reason: 'noPendingSignIn' };
  if (pending.expiresAt <= context.now()) {
    context.pending = null;
    return { kind: 'refused', reason: 'expired' };
  }
  const response = await postJson(context, V2 + route, body(pending.verifier), { Authorization: 'Operation ' + pending.handle });
  return interpret(context, response, pending.verifier);
}

export function interpret(context: Context, response: Response, verifier: string): SignInResult {
  if (isUnavailable(response.status)) return unavailable(response);
  const changes: Changes = {};
  let body: unknown = response.body;
  if (field(body, 'kind') === 'passwordChanged' && response.status === 200) {
    changes.passwordChanged = true;
    body = field(body, 'continuation');
  }
  if (field(body, 'kind') === 'mfaChanged' && response.status === 200) {
    changes.authenticatorChanged = true;
    if (field(body, 'passwordAlsoChanged') === true) changes.passwordChanged = true;
    body = field(body, 'continuation');
  }

  const kind = field(body, 'kind');
  if (kind === 'session' && response.status === 200) {
    context.pending = null;
    const session = sessionFromToken(field(body, 'session'), context.now(), 'v2');
    if (!session) return refused('invalidGrant', body);
    context.startSession(session);
    return { kind: 'signedIn', user: context.user.get()!, ...changes };
  }

  if (kind === 'challenge' && response.status === 200) {
    const challenge = field(body, 'challenge');
    const step = stepName(field(challenge, 'step'));
    const purpose = purposeName(field(challenge, 'purpose'));
    const handle = field(challenge, 'handle');
    const expiresAt = Date.parse(field(challenge, 'expiresAt') ?? '');
    context.pending = typeof handle === 'string' && handle
      ? { handle, verifier, step, purpose, expiresAt: Number.isFinite(expiresAt) ? expiresAt : Infinity } satisfies Pending
      : null;
    if (step === 'existingMfa' && context.pending) return purpose === 'login' ? { kind: 'mfaRequired' } : { kind: 'mfaRequired', purpose };
    const result: SignInResult = { kind: 'stepRequired', step, purpose, canContinue: context.pending !== null, ...changes };
    const authenticator = setup(field(challenge, 'newAuthenticator'));
    if (authenticator) result.authenticator = authenticator;
    return result;
  }

  if (kind === 'returnToLogin' && response.status === 200) {
    context.pending = null;
    context.endSession();
    return { kind: 'returnToLogin', ...changes };
  }

  if (kind === 'refused') {
    const reason = failureName(field(body, 'code'));
    if (reason === 'unavailable') return unavailable(response);
    if (!KEEPS_PENDING.has(reason)) context.pending = null;
    return refused(reason, body);
  }

  context.pending = null;
  return unavailable(response);
}

function setup(value: unknown): AuthenticatorSetup | undefined {
  const secret = field(value, 'secret');
  const uri = field(value, 'uri');
  const svg = field(value, 'svg');
  return typeof secret === 'string' && typeof uri === 'string' && typeof svg === 'string' ? { secret, uri, svg } : undefined;
}
