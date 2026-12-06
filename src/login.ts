import type { Context } from './context.ts';
import { type Response, field, isUnavailable, postJson, unavailable } from './http.ts';
import { createVerifier, sha256Challenge } from './pkce.ts';
import { failureName, refused, sessionFromToken, stepName } from './protocol.ts';
import type { SignInResult } from './types.ts';

const LOGIN = '/api/identity/v2/login';
const LOGIN_MFA = '/api/identity/v2/login/mfa';
const CANCEL = '/api/identity/v2/operations/cancel';

export async function signIn(context: Context, credentials: { username: string; password: string }): Promise<SignInResult> {
  const { username, password } = credentials ?? {};
  if (typeof username !== 'string' || typeof password !== 'string') {
    throw new TypeError('LoginJS: signIn needs { username, password } as strings.');
  }
  cancelPendingMfa(context);
  const verifier = createVerifier();
  const response = await postJson(context, LOGIN, { username, password, codeChallenge: await sha256Challenge(verifier) });
  return interpret(context, response, verifier);
}

export async function completeMfa(context: Context, code: string): Promise<SignInResult> {
  if (typeof code !== 'string') throw new TypeError('LoginJS: completeMfa needs the code as a string.');
  const pending = context.pendingMfa;
  if (!pending) return { kind: 'refused', reason: 'noPendingSignIn' };
  const response = await postJson(context, LOGIN_MFA, { code: code.trim(), codeVerifier: pending.verifier },
    { Authorization: 'Operation ' + pending.handle });
  return interpret(context, response, pending.verifier);
}

export function cancelPendingMfa(context: Context): void {
  const pending = context.pendingMfa;
  context.pendingMfa = null;
  if (pending) void postJson(context, CANCEL, { codeVerifier: pending.verifier }, { Authorization: 'Operation ' + pending.handle });
}

function interpret(context: Context, response: Response, verifier: string): SignInResult {
  if (isUnavailable(response.status)) return unavailable(response);
  const kind = field(response.body, 'kind');

  if (kind === 'session') {
    const session = sessionFromToken(field(response.body, 'session'), context.now(), 'v2');
    if (!session) {
      context.pendingMfa = null;
      return refused('invalidGrant', response.body);
    }
    context.pendingMfa = null;
    context.startSession(session);
    return { kind: 'signedIn', user: context.user.get()! };
  }

  if (kind === 'challenge') {
    const challenge = field(response.body, 'challenge');
    const step = stepName(field(challenge, 'step'));
    const handle = field(challenge, 'handle');
    if (step === 'existingMfa' && handle) {
      context.pendingMfa = { handle, verifier };
      return { kind: 'mfaRequired' };
    }
    context.pendingMfa = null;
    return { kind: 'stepRequired', step };
  }

  if (kind === 'refused') {
    const reason = failureName(field(response.body, 'code'));
    if (reason === 'unavailable') return unavailable(response);
    if (reason !== 'invalidProof') context.pendingMfa = null;
    return refused(reason, response.body);
  }

  return unavailable(response);
}
