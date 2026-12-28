import type { CryptoFunctions, SignInWindow, Visibility } from '../types.ts';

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

/** Null when the browser blocks the window. A second call finds the first window again, unless its link was cut. */
export function openSignInWindow(): SignInWindow | null {
  if (typeof window === 'undefined' || typeof window.open !== 'function') throw new TypeError('LoginJS: there are no windows here; use signInWithPage.');
  const [width, height] = [480, 720];
  const left = Math.max(0, window.screenX + (window.outerWidth - width) / 2);
  const top = Math.max(0, window.screenY + (window.outerHeight - height) / 2);
  const opened = window.open('', 'login-js', `popup,width=${width},height=${height},left=${Math.round(left)},top=${Math.round(top)}`);
  opened?.focus();
  return opened;
}

export function openPage(url: string): void {
  if (typeof location === 'undefined') throw new TypeError('LoginJS: there is no page here; pass navigate in create().');
  location.assign(url);
}
