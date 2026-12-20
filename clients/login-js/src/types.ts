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
  | Refused
  | Unavailable;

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
  signIn(credentials: { username: string; password: string }): Promise<SignInResult>;
  completeMfa(code: string): Promise<SignInResult>;
  confirmPassword(password: string): Promise<SignInResult>;
  changePassword(newPassword: string): Promise<SignInResult>;
  confirmAuthenticator(code: string): Promise<SignInResult>;
  recoverAuthenticator(details: { username: string; password: string; recoveryCode: string }): Promise<SignInResult>;
  cancelStep(): Promise<void>;
  getProviders(): Promise<Providers>;
  signInWithProvider(provider: Provider, options?: { returnUrl?: string }): Promise<{ kind: 'redirecting' } | Refused | Unavailable>;
  handleProviderReturn(url?: string): Promise<ProviderReturn | null>;
  requestPasswordReset(identifier: string): Promise<EmailResult>;
  requestEmailVerification(identifier: string): Promise<EmailResult>;
  openSecurityLink(link: { grant: string; purpose: LinkPurpose }): Promise<LinkResult>;
  completePasswordReset(handle: string, newPassword: string): Promise<{ kind: 'passwordReset' } | Refused | Unavailable>;
  completeEmailVerification(handle: string): Promise<{ kind: 'emailVerified'; redirectUrl: string | null } | Refused | Unavailable>;
  readDevice(userCode: string): Promise<DeviceResult>;
  approveDevice(userCode: string, credentials: { username: string; password: string }): Promise<DeviceResult>;
  denyDevice(userCode: string): Promise<DeviceResult>;
  createAppCode(request: { appId: string; codeChallenge: string; returnUrl?: string }): Promise<AppCodeResult>;
  signInWithPage(options?: { returnUrl?: string }): Promise<void>;
  handleRedirect(url?: string): Promise<RedirectResult>;
  getToken(options?: { renew?: boolean }): Promise<TokenResult>;
  fetch(input: RequestInfo | URL, init?: RequestInit): Promise<Response>;
  signOut(): Promise<void>;
  dispose(): void;
}
