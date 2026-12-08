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
  title?: string;
  logo?: string;
  primaryColor?: string;
  footnote?: string;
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

export const state = {
  root: null as unknown as ParentNode,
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
  booting: true,
  trail: [] as string[],
  emailMode: 'reset' as 'reset' | 'verify',
  passwordMode: 'change' as 'change' | 'enroll',
  link: null as { handle: string; purpose: string; maskedTarget?: string } | null,
  device: null as { userCode: string; clientName: string } | null,
  appCode: null as { appName: string; callbackUrl: string } | null,
  result: null as ResultScreen | null,
  username: '',
  signedInHere: false
};
