import type { CryptoFunctions } from '../types.ts';
import { encodeBase64url } from './base64url.ts';

export function createVerifier(crypto: CryptoFunctions): string {
  return encodeBase64url(crypto.getRandomValues(new Uint8Array(32)));
}

export async function sha256Challenge(crypto: CryptoFunctions, verifier: string): Promise<string> {
  return encodeBase64url(await digest(crypto, 'SHA-256', verifier));
}

export async function sha512HexChallenge(crypto: CryptoFunctions, verifier: string): Promise<string> {
  return Array.from(await digest(crypto, 'SHA-512', verifier), (byte) => byte.toString(16).padStart(2, '0')).join('').toUpperCase();
}

async function digest(crypto: CryptoFunctions, algorithm: string, verifier: string): Promise<Uint8Array> {
  return new Uint8Array(await crypto.digest(algorithm, Uint8Array.from(verifier, (char) => char.charCodeAt(0))));
}
