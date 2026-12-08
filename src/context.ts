import type { KeyValueStorage, Purpose, Session, SessionStore, Step, TokenResult, Unavailable } from './types.ts';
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
  storage: KeyValueStorage;
  redirectKey: string;
  providerKey: string;
  store: SessionStore;
  user: ReturnType<typeof createUserState>;
  fetch: typeof fetch;
  now: () => number;
  navigate: (url: string) => void;
  timeoutMs: number;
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
}
