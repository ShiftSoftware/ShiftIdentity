import type { AsyncKeyValueStorage, CryptoFunctions, KeyValueStorage, Purpose, Session, SessionStore, Step, TokenResult, Unavailable } from './types.ts';
import type { createUserState } from './user.ts';

export interface Pending {
  handle: string;
  verifier: string;
  step: Step;
  purpose: Purpose;
  expiresAt: number;
}

export interface Context {
  identityUrl: string;
  pageUrl: string;
  appId: string | undefined;
  language: string | undefined;
  storage: KeyValueStorage | AsyncKeyValueStorage;
  redirectKey: string;
  signedOutKey: string;
  cookieDomain: string | undefined;
  providerKey: string;
  store: SessionStore;
  user: ReturnType<typeof createUserState>;
  fetch: typeof fetch;
  now: () => number;
  navigate: (url: string) => void | Promise<void>;
  crypto: CryptoFunctions;
  lockName: string;
  timeoutMs: number;
  firstRefreshTimeoutMs: number;
  signOutTimeoutMs: number;
  skewMs: number;
  backoffInitialMs: number;
  backoffMaxMs: number;
  pending: Pending | null;
  refreshing: Promise<TokenResult> | null;
  failures: number;
  retryAt: number;
  lastFailure: Unavailable;
  generation: number;
  startSession(session: Session): void;
  endSession(): void;
  adopt(session: Session | null): void;
}
