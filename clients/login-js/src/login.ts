import type { Context, Pending } from './context.ts';
import type {
  AuthOutcome, CancelOperationRequest, CompleteMfaRequest, CompletePasswordChangeRequest, NewAuthenticatorSetup,
  PasswordChangeProofRequest, PasswordLoginRequest, RecoverMfaRequest
} from './generated/identity.ts';
import { IdentityV2Routes } from './generated/identity.ts';
import type { Response } from './http.ts';
import { isUnavailable, postJson, unavailable, v2 } from './http.ts';
import { createVerifier, sha256Challenge } from './lib/pkce.ts';
import { failureName, purposeName, refused, sessionFromToken, stepName } from './protocol.ts';
import type { AuthenticatorSetup, Changes, SignInResult } from './types.ts';

const KEEPS_PENDING = new Set(['invalidProof', 'invalidNewPassword']);

export async function signIn(context: Context, credentials: { username: string; password: string }): Promise<SignInResult> {
  const { username, password } = credentials ?? {};
  if (typeof username !== 'string' || typeof password !== 'string') {
    throw new TypeError('LoginJS: signIn needs { username, password } as strings.');
  }
  return start(context, IdentityV2Routes.login, (codeChallenge): PasswordLoginRequest => ({ username: username.trim(), password, codeChallenge }));
}

export async function recoverAuthenticator(context: Context, details: { username: string; password: string; recoveryCode: string }): Promise<SignInResult> {
  const { username, password, recoveryCode } = details ?? {};
  if (typeof username !== 'string' || typeof password !== 'string' || typeof recoveryCode !== 'string') {
    throw new TypeError('LoginJS: recoverAuthenticator needs { username, password, recoveryCode } as strings.');
  }
  return start(context, IdentityV2Routes.mfaRecover, (codeChallenge): RecoverMfaRequest =>
    ({ username: username.trim(), currentPassword: password, recoveryCode: recoveryCode.trim(), codeChallenge }));
}

export function completeMfa(context: Context, code: string): Promise<SignInResult> {
  if (typeof code !== 'string') throw new TypeError('LoginJS: completeMfa needs the code as a string.');
  const routes: Record<string, string> = { passwordChange: IdentityV2Routes.passwordChangeMfa, mfaReplacement: IdentityV2Routes.mfaExisting };
  const route = routes[context.pending?.purpose ?? ''] ?? IdentityV2Routes.loginMfa;
  return proceed(context, 'existingMfa', route, (codeVerifier): CompleteMfaRequest => ({ code: code.trim(), codeVerifier }));
}

export function confirmPassword(context: Context, password: string): Promise<SignInResult> {
  if (typeof password !== 'string') throw new TypeError('LoginJS: confirmPassword needs the password as a string.');
  const route = context.pending?.purpose === 'mfaEnrollment' ? IdentityV2Routes.mfaPassword : IdentityV2Routes.passwordChangePassword;
  return proceed(context, 'password', route, (codeVerifier): PasswordChangeProofRequest => ({ currentPassword: password, codeVerifier }));
}

export function changePassword(context: Context, newPassword: string): Promise<SignInResult> {
  if (typeof newPassword !== 'string') throw new TypeError('LoginJS: changePassword needs the new password as a string.');
  return proceed(context, 'passwordChange', IdentityV2Routes.passwordChangeComplete,
    (codeVerifier): CompletePasswordChangeRequest => ({ newPassword, codeVerifier }));
}

export function confirmAuthenticator(context: Context, code: string): Promise<SignInResult> {
  if (typeof code !== 'string') throw new TypeError('LoginJS: confirmAuthenticator needs the code as a string.');
  return proceed(context, 'mfaEnrollment', IdentityV2Routes.mfaConfirm, (codeVerifier): CompleteMfaRequest => ({ code: code.trim(), codeVerifier }));
}

export async function cancelStep(context: Context): Promise<boolean> {
  const pending = context.pending;
  context.pending = null;
  if (!pending) return true;
  return cancelOperation(context, pending.handle, pending.verifier);
}

async function cancelOperation(context: Context, handle: string, codeVerifier: string): Promise<boolean> {
  const body: CancelOperationRequest = { codeVerifier };
  const response = await postJson(context, v2(IdentityV2Routes.operationsCancel), body, { Authorization: 'Operation ' + handle });
  return (response.body as AuthOutcome | null)?.kind === 'cancelled';
}

export async function continueWith(context: Context, path: string, body: unknown, verifier: string): Promise<SignInResult> {
  const attempt = begin(context);
  return answered(context, attempt, await postJson(context, path, body), verifier);
}

function begin(context: Context): number {
  void cancelStep(context);
  return context.attempt += 1;
}

/** An answer counts only for the newest sign-in. A step that an older one opened is ended on the server. */
function answered(context: Context, attempt: number, response: Response, verifier: string): SignInResult {
  if (attempt === context.attempt) return interpret(context, response, verifier);
  const body = response.body as AuthOutcome | null;
  const outcome = body?.kind === 'passwordChanged' || body?.kind === 'mfaChanged' ? body.continuation : body;
  if (outcome?.kind === 'challenge' && outcome.challenge?.handle) void cancelOperation(context, outcome.challenge.handle, verifier);
  return { kind: 'refused', reason: 'noPendingSignIn' };
}

async function start(context: Context, route: string, body: (codeChallenge: string) => unknown): Promise<SignInResult> {
  const attempt = begin(context);
  const verifier = createVerifier(context.crypto);
  return answered(context, attempt, await postJson(context, v2(route), body(await sha256Challenge(context.crypto, verifier))), verifier);
}

async function proceed(context: Context, step: string, route: string, body: (codeVerifier: string) => unknown): Promise<SignInResult> {
  const pending = context.pending;
  if (!pending || pending.step !== step) return { kind: 'refused', reason: 'noPendingSignIn' };
  if (pending.expiresAt <= context.now()) {
    context.pending = null;
    return { kind: 'refused', reason: 'expired' };
  }
  const { attempt } = context;
  const response = await postJson(context, v2(route), body(pending.verifier), { Authorization: 'Operation ' + pending.handle });
  return answered(context, attempt, response, pending.verifier);
}

function interpret(context: Context, response: Response, verifier: string): SignInResult {
  if (isUnavailable(response.status)) return unavailable(response);
  const changes: Changes = {};
  let body = response.body as AuthOutcome | null;
  if (body?.kind === 'passwordChanged' && response.status === 200) {
    changes.passwordChanged = true;
    body = body.continuation;
  }
  if (body?.kind === 'mfaChanged' && response.status === 200) {
    changes.authenticatorChanged = true;
    if (body.passwordAlsoChanged === true) changes.passwordChanged = true;
    body = body.continuation;
  }

  if (body?.kind === 'session' && response.status === 200) {
    context.pending = null;
    const session = sessionFromToken(body.session, context.now());
    if (!session) return refused('invalidGrant', body);
    context.startSession(session);
    return { kind: 'signedIn', user: context.user.get()!, ...changes };
  }

  if (body?.kind === 'challenge' && response.status === 200) {
    const challenge = body.challenge;
    const step = stepName(challenge?.step);
    const purpose = purposeName(challenge?.purpose);
    const handle = challenge?.handle;
    const expiresAt = Date.parse(challenge?.expiresAt ?? '');
    context.pending = typeof handle === 'string' && handle
      ? { handle, verifier, step, purpose, expiresAt: Number.isFinite(expiresAt) ? expiresAt : Infinity } satisfies Pending
      : null;
    if (step === 'existingMfa' && context.pending) return purpose === 'login' ? { kind: 'mfaRequired' } : { kind: 'mfaRequired', purpose };
    const result: SignInResult = { kind: 'stepRequired', step, purpose, canContinue: context.pending !== null, ...changes };
    const authenticator = setup(challenge?.newAuthenticator);
    if (authenticator) result.authenticator = authenticator;
    return result;
  }

  if (body?.kind === 'returnToLogin' && response.status === 200) {
    context.pending = null;
    context.endSession();
    return { kind: 'returnToLogin', ...changes };
  }

  if (body?.kind === 'refused') {
    const reason = failureName(body.code);
    if (reason === 'unavailable') return unavailable(response);
    if (!KEEPS_PENDING.has(reason)) context.pending = null;
    return refused(reason, body);
  }

  context.pending = null;
  return unavailable(response);
}

function setup(value: NewAuthenticatorSetup | null | undefined): AuthenticatorSetup | undefined {
  const { secret, uri, svg } = value ?? {};
  return typeof secret === 'string' && typeof uri === 'string' && typeof svg === 'string' ? { secret, uri, svg } : undefined;
}
