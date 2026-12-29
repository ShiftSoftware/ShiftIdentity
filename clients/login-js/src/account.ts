import type { Context } from './context.ts';
import type {
  AuthOutcome, CompleteEmailVerificationRequest, CompletePasswordResetRequest, OpenSecurityLinkRequest,
  RequestSecurityEmail
} from './generated/identity.ts';
import { IdentityV2Routes } from './generated/identity.ts';
import type { Response } from './http.ts';
import { isUnavailable, postJson, unavailable, v2 } from './http.ts';
import { failureName, purposeName, purposeNumber, refused } from './protocol.ts';
import type { EmailResult, LinkPurpose, LinkResult, Refused, Unavailable } from './types.ts';

const LINK_PURPOSES: LinkPurpose[] = ['passwordResetEmail', 'passwordResetManual', 'emailVerify'];

export function requestPasswordReset(context: Context, identifier: string, options?: { language?: string }): Promise<EmailResult> {
  return requestEmail(context, IdentityV2Routes.passwordResetRequest, identifier, options?.language);
}

export function requestEmailVerification(context: Context, identifier: string, options?: { language?: string }): Promise<EmailResult> {
  return requestEmail(context, IdentityV2Routes.emailVerificationRequest, identifier, options?.language);
}

export async function openSecurityLink(context: Context, link: { grant: string; purpose: LinkPurpose }): Promise<LinkResult> {
  const { grant, purpose } = link ?? {};
  if (typeof grant !== 'string' || !LINK_PURPOSES.includes(purpose)) {
    throw new TypeError('LoginJS: openSecurityLink needs { grant, purpose } with a purpose of ' + LINK_PURPOSES.join(', ') + '.');
  }
  const request: OpenSecurityLinkRequest = { grant, purpose: purposeNumber(purpose) };
  const response = await postJson(context, v2(IdentityV2Routes.securityLinkOpen), request);
  const failure = failed(response);
  if (failure) return failure;
  const body = response.body as AuthOutcome | null;
  if (body?.kind !== 'securityLinkOpened' || typeof body.pageHandle !== 'string' || !body.pageHandle ||
    purposeName(body.purpose) !== purpose || !(Date.parse(body.expiresAt) > context.now())) return refused('invalidGrant', body);
  return { kind: 'linkOpened', handle: body.pageHandle, maskedTarget: String(body.maskedTarget ?? ''), purpose, expiresAt: body.expiresAt };
}

export async function completePasswordReset(context: Context, handle: string, newPassword: string): Promise<{ kind: 'passwordReset' } | Refused | Unavailable> {
  if (typeof handle !== 'string' || typeof newPassword !== 'string') throw new TypeError('LoginJS: completePasswordReset needs the handle and the new password as strings.');
  const request: CompletePasswordResetRequest = { pageHandle: handle, newPassword };
  const response = await postJson(context, v2(IdentityV2Routes.passwordResetComplete), request);
  const failure = failed(response);
  if (failure) return failure;
  return (response.body as AuthOutcome | null)?.kind === 'returnToLogin' ? { kind: 'passwordReset' } : refused('invalidGrant', response.body);
}

export async function completeEmailVerification(context: Context, handle: string): Promise<{ kind: 'emailVerified'; redirectUrl: string | null } | Refused | Unavailable> {
  if (typeof handle !== 'string') throw new TypeError('LoginJS: completeEmailVerification needs the handle as a string.');
  const request: CompleteEmailVerificationRequest = { pageHandle: handle };
  const response = await postJson(context, v2(IdentityV2Routes.emailVerificationComplete), request);
  const failure = failed(response);
  if (failure) return failure;
  const body = response.body as AuthOutcome | null;
  if (body?.kind !== 'emailVerificationCompleted') return refused('invalidGrant', body);
  return { kind: 'emailVerified', redirectUrl: typeof body.redirectUrl === 'string' && body.redirectUrl ? body.redirectUrl : null };
}

async function requestEmail(context: Context, route: string, identifier: string, language = context.language): Promise<EmailResult> {
  if (typeof identifier !== 'string') throw new TypeError('LoginJS: the username or email must be a string.');
  if (language !== undefined && typeof language !== 'string') throw new TypeError('LoginJS: language must be a string.');
  const request: Partial<RequestSecurityEmail> = { identifier: identifier.trim() };
  if (language) request.language = language;
  const response = await postJson(context, v2(route), request);
  const failure = failed(response);
  if (failure) return failure;
  return (response.body as AuthOutcome | null)?.kind === 'deliveryRequested' ? { kind: 'emailRequested' } : refused('invalidGrant', response.body);
}

export function failed(response: Response): Refused | Unavailable | null {
  if (isUnavailable(response.status)) return unavailable(response);
  const body = response.body as AuthOutcome | null;
  if (body?.kind === 'refused') {
    const reason = failureName(body.code);
    return reason === 'unavailable' ? unavailable(response) : refused(reason, body);
  }
  if (response.status < 200 || response.status > 299) return refused('invalidGrant', response.body);
  return null;
}
