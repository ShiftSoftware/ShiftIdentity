import type { LoginClient, Providers } from '../types.ts';

export interface PageLanguage {
  culture: string;
  label: string;
  rtl: boolean;
  font: string | null;
  headingFont: string | null;
  strings: string | null;
}

export interface PageConfig {
  organization?: string;
  title?: string;
  logo?: string;
  icon?: string;
  primaryColor?: string;
  footnote?: string;
  providers?: { microsoft?: boolean; google?: boolean };
  helpGuideUrl?: string;
  api?: string;
  cookieDomain?: string | boolean;
  fonts?: { family: string; src: string; weight?: string | number; style?: string; unicodeRange?: string }[];
  languages?: (string | { culture: string; label?: string; rtl?: boolean; font?: string; headingFont?: string; strings?: string })[];
}

export interface ResultScreen {
  tone: 'success' | 'danger';
  icon?: 'success' | 'danger' | 'device';
  title: string;
  text: string;
  bold?: string[];
  raw?: boolean;
  action: string;
  onAction: () => unknown;
}

const initial = () => ({
  root: null as unknown as ParentNode,
  host: null as unknown as HTMLElement,
  signal: null as unknown as AbortSignal,
  app: false,
  returnUrl: '',
  onSignedIn: null as ((returnUrl: string) => void) | null,
  route: 'login',
  query: new URLSearchParams(),
  config: {} as PageConfig,
  dictionary: {} as Record<string, string>,
  language: null as PageLanguage | null,
  client: null as unknown as LoginClient,
  providers: { microsoft: false, google: false, microsoftDomains: [] } as Providers,
  provider: null as string | null,
  providerReturnUrl: '',
  view: null as string | null,
  /** Where the person is, the places behind it, and the first one. See places.ts. */
  place: 'signIn',
  trail: [] as string[],
  home: 'signIn',
  /** Counts the times the person left a place, so that an answer that comes after it is not shown. */
  left: 0,
  /** The sign-in is done, and the page only waits for the app. The browser's history then changes nothing. */
  finished: false,
  /** The browser is on its way back. A second press must not take the person off the page. */
  goingBack: false,
  emailMode: 'reset' as 'reset' | 'verify',
  passwordMode: 'change' as 'change' | 'enroll',
  link: null as { handle: string; purpose: string; maskedTarget?: string } | null,
  device: null as { userCode: string; clientName: string; state: string } | null,
  appCode: null as { appName: string; callbackUrl: string } | null,
  appCodeUser: undefined as string | undefined,
  result: null as ResultScreen | null,
  username: ''
});

export const state = initial();

export function resetState() {
  Object.assign(state, initial());
}
