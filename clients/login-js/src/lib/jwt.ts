import { decodeBase64urlText } from './base64url.ts';

export function tokenPayload(token: string): Record<string, any> | null {
  try {
    return JSON.parse(decodeBase64urlText(token.split('.')[1]));
  } catch {
    return null;
  }
}
