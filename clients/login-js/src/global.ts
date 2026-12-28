import { create } from './index.ts';
import type { LoginClient, Options } from './types.ts';

// How often Shift's Blazor apps renew the session, which also records the user's last activity.
const REFRESH_SECONDS = 50;

const FUNCTIONS = [
  'getUser', 'onUserChange', 'onSessionChange', 'signIn', 'completeMfa', 'confirmPassword', 'changePassword', 'confirmAuthenticator',
  'recoverAuthenticator', 'cancelStep', 'getProviders', 'signInWithProvider', 'handleProviderReturn',
  'requestPasswordReset', 'requestEmailVerification', 'openSecurityLink', 'completePasswordReset',
  'completeEmailVerification', 'readDevice', 'approveDevice', 'denyDevice', 'createAppCode', 'signInWithPage',
  'signInWithWindow', 'handleRedirect', 'getToken', 'fetch', 'signOut'
] as const;

export type ShiftAuth = Pick<LoginClient, typeof FUNCTIONS[number]> & {
  /** Sets or changes the options. Call it before the first use of a function. */
  configure(options: Partial<Options>): void;
};

declare global {
  interface Window {
    readonly shiftAuth: ShiftAuth;
    shiftAuthOptions?: Partial<Options>;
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

/** The options the client is created with: the script tag's data attributes, then the page's shiftAuthOptions over them. */
export function globalOptions(target: Record<string, any>, data: Record<string, string | undefined> = {}): Options {
  const given = Object.entries({ ...fromAttributes(data, target.location?.origin), ...target.shiftAuthOptions });
  return Object.fromEntries(given.filter(([, value]) => value !== undefined)) as unknown as Options;
}

/** Puts shiftAuth on the target. Its client is created at the first use of a function. */
export function install(target: Record<string, any>, data: Record<string, string | undefined> = {}): void {
  let client: LoginClient | null = null;
  const use = () => client ??= create(globalOptions(target, data));
  const shiftAuth: Record<string, unknown> = {
    configure(options: Partial<Options>) {
      client?.dispose();
      client = null;
      target.shiftAuthOptions = { ...target.shiftAuthOptions, ...options };
    }
  };
  for (const name of FUNCTIONS) shiftAuth[name] = (...args: unknown[]) => (use()[name] as (...values: unknown[]) => unknown)(...args);
  target.shiftAuth = shiftAuth;
}

if (typeof window !== 'undefined' && typeof document !== 'undefined') {
  const script = [...document.scripts].find((item) => item.src === import.meta.url);
  install(window, script?.dataset);
}
