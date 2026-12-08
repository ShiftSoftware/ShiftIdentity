import type { Context } from './context.ts';
import { type Response, field, isUnavailable, postJson, unavailable } from './http.ts';
import { failureName, purposeName, purposeNumber, refused } from './protocol.ts';
import type { EmailResult, LinkPurpose, LinkResult, Refused, Unavailable } from './types.ts';

const V2 = '/api/identity/v2/';
const LINK_PURPOSES: LinkPurpose[] = ['passwordResetEmail', 'passwordResetManual', 'emailVerify'];

export function requestPasswordReset(context: Context, identifier: string): Promise<EmailResult> {
  return requestEmail(context, 'password-reset/request', identifier);
}

export function requestEmailVerification(context: Context, identifier: string): Promise<EmailResult> {
  return requestEmail(context, 'email-verification/request', identifier);
}

export async function openSecurityLink(context: Context, link: { grant: string; purpose: LinkPurpose }): Promise<LinkResult> {
  const { grant, purpose } = link ?? {};
  if (typeof grant !== 'string' || !LINK_PURPOSES.includes(purpose)) {
    throw new TypeError('LoginJS: openSecurityLink needs { grant, purpose } with a purpose of ' + LINK_PURPOSES.join(', ') + '.');
  }
  const response = await postJson(context, V2 + 'security-link/open', { grant, purpose: purposeNumber(purpose) });
  const failure = failed(response);
  if (failure) return failure;
  const handle = field(response.body, 'pageHandle');
  const opened = purposeName(field(response.body, 'purpose'));
  const expiresAt = field(response.body, 'expiresAt');
  if (field(response.body, 'kind') !== 'securityLinkOpened' || typeof handle !== 'string' || !handle || opened !== purpose ||
    !(Date.parse(expiresAt) > context.now())) return refused('invalidGrant', response.body);
  return { kind: 'linkOpened', handle, maskedTarget: String(field(response.body, 'maskedTarget') ?? ''), purpose, expiresAt };
}

export async function completePasswordReset(context: Context, handle: string, newPassword: string): Promise<{ kind: 'passwordReset' } | Refused | Unavailable> {
  if (typeof handle !== 'string' || typeof newPassword !== 'string') throw new TypeError('LoginJS: completePasswordReset needs the handle and the new password as strings.');
  const response = await postJson(context, V2 + 'password-reset/complete', { pageHandle: handle, newPassword });
  const failure = failed(response);
  if (failure) return failure;
  return field(response.body, 'kind') === 'returnToLogin' ? { kind: 'passwordReset' } : refused('invalidGrant', response.body);
}

export async function completeEmailVerification(context: Context, handle: string): Promise<{ kind: 'emailVerified'; redirectUrl: string | null } | Refused | Unavailable> {
  if (typeof handle !== 'string') throw new TypeError('LoginJS: completeEmailVerification needs the handle as a string.');
  const response = await postJson(context, V2 + 'email-verification/complete', { pageHandle: handle });
  const failure = failed(response);
  if (failure) return failure;
  if (field(response.body, 'kind') !== 'emailVerificationCompleted') return refused('invalidGrant', response.body);
  const redirectUrl = field(response.body, 'redirectUrl');
  return { kind: 'emailVerified', redirectUrl: typeof redirectUrl === 'string' && redirectUrl ? redirectUrl : null };
}

async function requestEmail(context: Context, route: string, identifier: string): Promise<EmailResult> {
  if (typeof identifier !== 'string') throw new TypeError('LoginJS: the username or email must be a string.');
  const body: Record<string, string> = { identifier: identifier.trim() };
  if (context.language) body.language = context.language;
  const response = await postJson(context, V2 + route, body);
  const failure = failed(response);
  if (failure) return failure;
  return field(response.body, 'kind') === 'deliveryRequested' ? { kind: 'emailRequested' } : refused('invalidGrant', response.body);
}

export function failed(response: Response): Refused | Unavailable | null {
  if (isUnavailable(response.status)) return unavailable(response);
  if (field(response.body, 'kind') === 'refused') {
    const reason = failureName(field(response.body, 'code'));
    return reason === 'unavailable' ? unavailable(response) : refused(reason, response.body);
  }
  if (response.status < 200 || response.status > 299) return refused('invalidGrant', response.body);
  return null;
}
