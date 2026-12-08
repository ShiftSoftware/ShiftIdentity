import {
  type AuthenticationRefused, AuthenticationFailure, AuthenticationOperationPurpose, AuthenticationStep, DeviceAuthorizationState,
  PasswordPolicyFailure, type ShiftEntityResponse, type TokenDTO
} from './generated/identity.ts';
import type { Refused, Session } from './types.ts';

function enumName(names: Record<string, number>, value: unknown): string {
  if (typeof value === 'number') return Object.keys(names).find((name) => names[name] === value) ?? String(value);
  if (typeof value === 'string') return Object.keys(names).find((name) => name.toLowerCase() === value.toLowerCase()) ?? value;
  return 'unknown';
}

export const failureName = (code: unknown): string => enumName(AuthenticationFailure, code);
// Login JS has always called the NewMfa step mfaEnrollment, the name of its purpose.
export const stepName = (step: unknown): string => {
  const name = enumName(AuthenticationStep, step);
  return name === 'newMfa' ? 'mfaEnrollment' : name;
};
export const purposeName = (purpose: unknown): string => enumName(AuthenticationOperationPurpose, purpose ?? AuthenticationOperationPurpose.login);
export const purposeNumber = (purpose: keyof typeof AuthenticationOperationPurpose): AuthenticationOperationPurpose => AuthenticationOperationPurpose[purpose];
export const deviceStateName = (state: unknown): string => enumName(DeviceAuthorizationState, state);

export function refused(reason: string, body: unknown): Refused {
  const result: Refused = { kind: 'refused', reason };
  const answer = body as Partial<AuthenticationRefused & ShiftEntityResponse<unknown>> | null;
  const message = answer?.error ?? answer?.message?.body;
  if (typeof message === 'string' && message) result.serverMessage = message;
  const passwordFailure = answer?.passwordFailure;
  if (passwordFailure !== undefined && passwordFailure !== null) result.passwordFailure = enumName(PasswordPolicyFailure, passwordFailure);
  return result;
}

export function tokenPayload(token: string): Record<string, any> | null {
  try {
    const part = token.split('.')[1].replace(/-/g, '+').replace(/_/g, '/');
    const bytes = Uint8Array.from(atob(part), (char) => char.charCodeAt(0));
    return JSON.parse(new TextDecoder().decode(bytes));
  } catch {
    return null;
  }
}

function isV2AccessToken(token: string, lifetime: number): boolean {
  const claims = tokenPayload(token);
  return lifetime <= 900 && claims?.shift_schema === '2' && claims?.shift_purpose === 'access';
}

export function sessionFromToken(token: unknown, receivedAt: number, source: Session['source']): Session | null {
  const dto = token as Partial<TokenDTO> | null | undefined;
  const accessToken = dto?.token;
  const refreshToken = dto?.refreshToken;
  const accessLifetime = dto?.tokenLifeTimeInSeconds;
  const refreshLifetime = dto?.refreshTokenLifeTimeInSeconds;
  const flow = dto?.flow;
  if (typeof accessToken !== 'string' || !accessToken || typeof refreshToken !== 'string' || !refreshToken) return null;
  if (typeof accessLifetime !== 'number' || accessLifetime <= 0) return null;
  if (flow !== undefined && flow !== null && flow !== 0 && String(flow).toLowerCase() !== 'none') return null;
  if (source === 'v2' && !isV2AccessToken(accessToken, accessLifetime)) return null;
  return {
    accessToken,
    accessExpiresAt: receivedAt + accessLifetime * 1000,
    refreshToken,
    refreshExpiresAt: typeof refreshLifetime === 'number' ? receivedAt + refreshLifetime * 1000 : null,
    userData: dto?.userData ?? null,
    source
  };
}
