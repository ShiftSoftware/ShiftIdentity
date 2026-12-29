import type { AuthenticationOperationPurpose, AuthenticationStep, DeviceAuthorizationState } from './generated/identity.ts';

export interface Session {
  accessToken: string;
  accessExpiresAt: number;
  refreshToken: string;
  refreshExpiresAt: number | null;
  userData: unknown;
}

export interface User {
  id: string;
  username: string;
  fullName: string;
  emails: { email: string; isVerified: boolean }[];
  phones: { phone: string; isVerified: boolean }[];
  companyType: number | null;
  accessTrees: string[];
}

export type Step = Exclude<keyof typeof AuthenticationStep, 'newMfa'> | 'mfaEnrollment' | string;

export type Purpose = keyof typeof AuthenticationOperationPurpose | string;

export interface AuthenticatorSetup {
  secret: string;
  uri: string;
  svg: string;
}

export type Unavailable = { kind: 'temporarilyUnavailable'; cause: 'network' | 'timeout' | 'server'; status?: number };

export type Refused = { kind: 'refused'; reason: string; serverMessage?: string; passwordFailure?: string };

export interface Changes {
  passwordChanged?: true;
  authenticatorChanged?: true;
}

export type StepRequired = {
  kind: 'stepRequired';
  step: Step;
  purpose: Purpose;
  canContinue: boolean;
  authenticator?: AuthenticatorSetup;
} & Changes;

export type SignInResult =
  | ({ kind: 'signedIn'; user: User } & Changes)
  | { kind: 'mfaRequired'; purpose?: Purpose }
  | StepRequired
  | ({ kind: 'returnToLogin' } & Changes)
  | Refused
  | Unavailable;

export type RedirectResult =
  | { kind: 'signedIn'; user: User; returnUrl: string }
  /** The page is in the window of signInWithWindow. It closes, unless no page received the answer. */
  | { kind: 'window'; received: boolean }
  | Refused
  | Unavailable;

export type WindowResult =
  | { kind: 'signedIn'; user: User }
  /** The browser did not open the window. Ask the user to allow it, and call again on their next click. */
  | { kind: 'blocked' }
  /** A later call took the place of this one, or the user signed out here. */
  | { kind: 'cancelled' }
  | Refused
  | Unavailable;

/**
 * ended: Identity no longer accepts the session that this page was using, and the user has not signed out. A page can keep
 * what the user has typed and ask for a new sign-in. signedOut: the user signed out, here or in another tab or app that
 * shares the session, or the page started with a session that had already ended.
 */
export type SessionChange =
  | { state: 'signedIn'; userId: string }
  | { state: 'ended'; userId: string; reason: string }
  | { state: 'signedOut' };

/** The part of a browser window that signInWithWindow uses. */
export interface SignInWindow {
  location: { href: string };
}

export type TokenResult =
  | { kind: 'tokenAvailable'; token: string; expiresAt: number }
  | { kind: 'signInRequired'; reason: string; step?: Step }
  | (Unavailable & { retryAfter: number });

export type Provider = 'microsoft' | 'google';

export interface Providers {
  microsoft: boolean;
  google: boolean;
  microsoftDomains: string[];
}

export type ProviderReturn = SignInResult & { provider: Provider; returnUrl: string };

export type EmailResult = { kind: 'emailRequested' } | Refused | Unavailable;

export type LinkPurpose = 'passwordResetEmail' | 'passwordResetManual' | 'emailVerify';

export type LinkResult =
  | { kind: 'linkOpened'; handle: string; maskedTarget: string; purpose: LinkPurpose; expiresAt: string }
  | Refused
  | Unavailable;

export type DeviceState = keyof typeof DeviceAuthorizationState | string;

export type DeviceResult =
  | { kind: 'device'; userCode: string; clientName: string; accountName: string | null; state: DeviceState; expiresAt: string }
  | StepRequired
  | Refused
  | Unavailable;

export type AppCodeResult =
  | { kind: 'appCode'; code: string; appId: string; appName: string; redirectUri: string; returnUrl: string; callbackUrl: string }
  | { kind: 'signInRequired'; reason: string; step?: Step }
  | Refused
  | Unavailable;

export interface KeyValueStorage {
  getItem(key: string): string | null;
  setItem(key: string, value: string): void;
  removeItem(key: string): void;
}

export interface AsyncKeyValueStorage {
  getItem(key: string): Promise<string | null>;
  setItem(key: string, value: string): Promise<void>;
  removeItem(key: string): Promise<void>;
}

export interface SessionStore {
  read(): Session | null;
  write(session: Session): void;
  clear(): void;
  onOtherTabChange?(listener: () => void): () => void;
  /** Set when apps on other addresses of this domain share the session through a cookie. */
  cookieDomain?: string;
}

export interface RefreshOptions {
  beforeExpiry?: boolean;
  everySeconds?: number;
}

export interface Visibility {
  isVisible(): boolean;
  onChange(listener: () => void): () => void;
}

export interface CryptoFunctions {
  getRandomValues(bytes: Uint8Array<ArrayBuffer>): Uint8Array;
  randomUUID(): string;
  digest(algorithm: string, data: Uint8Array<ArrayBuffer>): Promise<ArrayBuffer>;
}

export interface Options {
  identityUrl: string;
  appId?: string;
  storageKey?: string;
  cookieDomain?: string;
  pageUrl?: string;
  storage?: KeyValueStorage | AsyncKeyValueStorage;
  sessionStore?: SessionStore;
  language?: string;
  fetch?: typeof fetch;
  now?: () => number;
  navigate?: (url: string) => void | Promise<void>;
  openWindow?: () => SignInWindow | null;
  refresh?: RefreshOptions;
  visibility?: Visibility;
  crypto?: CryptoFunctions;
}

export interface BlazorRef {
  invokeMethodAsync(method: string, ...args: unknown[]): Promise<unknown>;
}

export interface LoginClient {
  readonly ready: Promise<void>;
  getUser(): User | null;
  onUserChange(listener: (user: User | null) => void): () => void;
  onUserChange(blazor: BlazorRef, method: string): () => void;
  /** Runs before onUserChange, in every tab, and also when the same user is back. */
  onSessionChange(listener: (change: SessionChange) => void): () => void;
  onSessionChange(blazor: BlazorRef, method: string): () => void;
  signIn(credentials: { username: string; password: string }): Promise<SignInResult>;
  completeMfa(code: string): Promise<SignInResult>;
  confirmPassword(password: string): Promise<SignInResult>;
  changePassword(newPassword: string): Promise<SignInResult>;
  confirmAuthenticator(code: string): Promise<SignInResult>;
  recoverAuthenticator(details: { username: string; password: string; recoveryCode: string }): Promise<SignInResult>;
  /** False when the server did not confirm it: the step may have been completed. */
  cancelStep(): Promise<boolean>;
  getProviders(): Promise<Providers>;
  signInWithProvider(provider: Provider, options?: { returnUrl?: string }): Promise<{ kind: 'redirecting' } | Refused | Unavailable>;
  handleProviderReturn(url?: string): Promise<ProviderReturn | null>;
  /** The language of the email; without it, the client's own. */
  requestPasswordReset(identifier: string, options?: { language?: string }): Promise<EmailResult>;
  requestEmailVerification(identifier: string, options?: { language?: string }): Promise<EmailResult>;
  openSecurityLink(link: { grant: string; purpose: LinkPurpose }): Promise<LinkResult>;
  completePasswordReset(handle: string, newPassword: string): Promise<{ kind: 'passwordReset' } | Refused | Unavailable>;
  completeEmailVerification(handle: string): Promise<{ kind: 'emailVerified'; redirectUrl: string | null } | Refused | Unavailable>;
  readDevice(userCode: string): Promise<DeviceResult>;
  approveDevice(userCode: string, credentials: { username: string; password: string }): Promise<DeviceResult>;
  denyDevice(userCode: string): Promise<DeviceResult>;
  createAppCode(request: { appId: string; codeChallenge: string; returnUrl?: string }): Promise<AppCodeResult>;
  signInWithPage(options?: { returnUrl?: string }): Promise<void>;
  /**
   * Opens Identity's page in a small window, so that this page stays as it is. Call it directly in the user's click.
   * loginUrl is only for an app on Identity's own address, which shares the session of Identity's sign-in page.
   */
  signInWithWindow(options?: { loginUrl?: string }): Promise<WindowResult>;
  handleRedirect(url?: string): Promise<RedirectResult>;
  getToken(options?: { renew?: boolean }): Promise<TokenResult>;
  fetch(input: RequestInfo | URL, init?: RequestInit): Promise<Response>;
  signOut(): Promise<void>;
  dispose(): void;
}
