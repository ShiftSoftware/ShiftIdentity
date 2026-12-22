import { create } from './index.ts';
import type { LoginClient, Options } from './types.ts';

// How often Shift's Blazor apps renew the session, which also records the user's last activity.
const REFRESH_SECONDS = 50;

const FUNCTIONS = [
  'getUser', 'onUserChange', 'signIn', 'completeMfa', 'confirmPassword', 'changePassword', 'confirmAuthenticator',
  'recoverAuthenticator', 'cancelStep', 'getProviders', 'signInWithProvider', 'handleProviderReturn',
  'requestPasswordReset', 'requestEmailVerification', 'openSecurityLink', 'completePasswordReset',
  'completeEmailVerification', 'readDevice', 'approveDevice', 'denyDevice', 'createAppCode', 'signInWithPage',
  'handleRedirect', 'getToken', 'signOut'
] as const;

export type GlobalFunctions = Pick<LoginClient, typeof FUNCTIONS[number]> & {
  /** The client's fetch, which adds the access token. The browser's own fetch stays as it is. */
  authFetch: LoginClient['fetch'];
  /** Sets or changes the options. Call it before the first use of auth or of a function. */
  configureAuth(options: Partial<Options>): void;
};

declare global {
  interface Window extends GlobalFunctions {
    readonly auth: LoginClient;
    loginJsOptions?: Partial<Options>;
  }
}

function fromAttributes(data: Record<string, string | undefined>, origin: string | undefined): Partial<Options> {
  const seconds = Number(data.refreshSeconds);
  return {
    identityUrl: data.identityUrl ?? origin,
    pageUrl: data.pageUrl,
    appId: data.appId,
    cookieDomain: data.cookieDomain,
    language: data.language,
    refresh: data.refresh === 'off' ? { beforeExpiry: false } : { everySeconds: seconds >= 10 ? seconds : REFRESH_SECONDS }
  };
}

/** The options auth is created with: the script tag's data attributes, then the page's loginJsOptions over them. */
export function globalOptions(target: Record<string, any>, data: Record<string, string | undefined> = {}): Options {
  const given = Object.entries({ ...fromAttributes(data, target.location?.origin), ...target.loginJsOptions });
  return Object.fromEntries(given.filter(([, value]) => value !== undefined)) as unknown as Options;
}

/** Puts auth and its functions on the target. The client is created at its first use. */
export function install(target: Record<string, any>, data: Record<string, string | undefined> = {}): void {
  let client: LoginClient | null = null;
  const use = () => client ??= create(globalOptions(target, data));

  Object.defineProperty(target, 'auth', { get: use, configurable: true });
  target.configureAuth = (options: Partial<Options>) => {
    client?.dispose();
    client = null;
    target.loginJsOptions = { ...target.loginJsOptions, ...options };
  };
  for (const name of FUNCTIONS) target[name] = (...args: unknown[]) => (use()[name] as (...values: unknown[]) => unknown)(...args);
  target.authFetch = (input: RequestInfo | URL, init?: RequestInit) => use().fetch(input, init);
}

if (typeof window !== 'undefined' && typeof document !== 'undefined') {
  const script = [...document.scripts].find((item) => item.src === import.meta.url);
  install(window, script?.dataset);
}
