import type { CryptoFunctions, Visibility } from '../types.ts';

// React Native has a window without addEventListener, and no document or location.
export function onStorageChange(key: string, listener: () => void): () => void {
  if (typeof globalThis.addEventListener !== 'function' || typeof document === 'undefined') return () => {};
  const handle = (event: StorageEvent) => {
    if (event.key === key || event.key === null) listener();
  };
  window.addEventListener('storage', handle);
  return () => window.removeEventListener('storage', handle);
}

export const pageVisibility: Visibility = {
  isVisible: () => typeof document === 'undefined' || document.visibilityState !== 'hidden',
  onChange(listener) {
    if (typeof document === 'undefined') return () => {};
    document.addEventListener('visibilitychange', listener);
    return () => document.removeEventListener('visibilitychange', listener);
  }
};

export const webCrypto: CryptoFunctions = {
  getRandomValues: (bytes) => crypto.getRandomValues(bytes),
  randomUUID: () => crypto.randomUUID(),
  digest: (algorithm, data) => crypto.subtle.digest(algorithm, data)
};

export function pageAddress(): string {
  if (typeof location === 'undefined') throw new TypeError('LoginJS: there is no page address here; pass the URL that opened the app.');
  return location.href;
}

export function openPage(url: string): void {
  if (typeof location === 'undefined') throw new TypeError('LoginJS: there is no page here; pass navigate in create().');
  location.assign(url);
}
