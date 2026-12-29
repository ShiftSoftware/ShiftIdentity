import type { AsyncKeyValueStorage, CryptoFunctions, KeyValueStorage, Purpose, Session, SessionStore, SignInWindow, Step, TokenResult, Unavailable } from './types.ts';
import type { createSessionState } from './session-state.ts';
import type { createUserState } from './user.ts';
import type { WindowAttempt } from './window.ts';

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
  session: ReturnType<typeof createSessionState>;
  fetch: typeof fetch;
  now: () => number;
  navigate: (url: string) => void | Promise<void>;
  openWindow: () => SignInWindow | null;
  windowAttempt: WindowAttempt | null;
  crypto: CryptoFunctions;
  lockName: string;
  timeoutMs: number;
  firstRefreshTimeoutMs: number;
  signOutTimeoutMs: number;
  skewMs: number;
  backoffInitialMs: number;
  backoffMaxMs: number;
  pending: Pending | null;
  /** Counts the sign-ins that began, so that a late answer to an older one changes nothing. */
  attempt: number;
  refreshing: Promise<TokenResult> | null;
  failures: number;
  retryAt: number;
  lastFailure: Unavailable;
  generation: number;
  /** How often this page signed out, so that a sign-in that was on its way then does not bring the user back. */
  signOuts: number;
  startSession(session: Session): void;
  /** Without a reason, the user signed out. */
  endSession(reason?: string): void;
  adopt(session: Session | null): void;
}
