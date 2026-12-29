import { state } from './state.ts';
import type { PageConfig, PageLanguage } from './state.ts';

const RTL_LANGUAGES = ['ar', 'ku', 'ckb', 'fa', 'he', 'ur'];
const KNOWN: Record<string, { label: string; rtl?: boolean }> = {
  en: { label: 'English' },
  ar: { label: 'العربية', rtl: true },
  ku: { label: 'کوردی', rtl: true },
  ru: { label: 'Русский' }
};
const fontFile = (path: string) => new URL('../../fonts/' + path, import.meta.url).href;
const FONTS: NonNullable<PageConfig['fonts']> = [
  { family: 'Login Arabic', src: fontFile('noto-kufi-arabic/arabic-wght.woff2'), weight: '100 900', unicodeRange: 'U+0600-06FF, U+0750-077F, U+0870-088E, U+0890-0891, U+0898-08E1, U+08E3-08FF, U+200C-200E, U+2010-2011, U+204F, U+2E41, U+FB50-FDFF, U+FE70-FE74, U+FE76-FEFC' }
];
const APP_SETTINGS = ['appsettings.json', 'appsettings.Production.json', 'appsettings.Staging.json', 'appsettings.Development.json'];
const ENGLISH: Record<string, string> = { 'The app is trying to access your account': "The app '{0}' is trying to access your account" };

export interface Site {
  api: string;
  cookieDomain?: string;
  helpGuideUrl?: string;
}

export async function loadJson(url: string): Promise<Record<string, any> | null> {
  try {
    const response = await fetch(url, { cache: 'no-cache' });
    if (!response.ok) return null;
    const value = await response.json();
    return value && typeof value === 'object' ? value : null;
  } catch {
    return null;
  }
}

export async function loadConfig(url: string): Promise<PageConfig> {
  return (await loadJson(url)) ?? {};
}

export function isLightColor(color: string): boolean {
  const digits = /^#([0-9a-f]{3,8})$/i.exec(color.trim())?.[1];
  if (!digits) return false;
  const pairs = digits.length < 6 ? [...digits].map((digit) => digit + digit) : digits.match(/../g)!;
  const [red, green, blue] = pairs.map((pair) => {
    const value = parseInt(pair, 16) / 255;
    return value <= 0.04045 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4;
  });
  return 1.05 / (0.2126 * red + 0.7152 * green + 0.0722 * blue + 0.05) < 3;
}

const originOf = (value: unknown) => {
  try {
    return typeof value === 'string' ? new URL(value).origin : null;
  } catch {
    return null;
  }
};

// The host's Blazor client settings already know this page's API: pick the file whose FrontEndBaseUrl is this origin.
export async function findSite(config: PageConfig): Promise<Site> {
  const files = await Promise.all(APP_SETTINGS.map((file) => loadJson('/' + file)));
  const settings = files.find((file) => originOf(file?.FrontEndBaseUrl) === location.origin)
    ?? files.find((file) => typeof file?.BaseURL === 'string' && !file.FrontEndBaseUrl)
    ?? {};
  const text = (value: unknown) => typeof value === 'string' && value ? value : undefined;
  const cookieDomain = config.cookieDomain === true ? text(settings.CookieDomain) : text(config.cookieDomain);
  return {
    api: text(config.api) ?? text(settings.BaseURL) ?? location.origin,
    cookieDomain,
    helpGuideUrl: text(config.helpGuideUrl) ?? text(settings.HelpGuideUrl)
  };
}

export function languages(): PageLanguage[] {
  const configured = state.config.languages;
  const list = Array.isArray(configured) && configured.length ? configured : ['en-US'];
  return list.map((item) => typeof item === 'string' ? { culture: item } : item).filter((item) => item && typeof item.culture === 'string').map((item: any) => {
    const code = item.culture.split('-')[0].toLowerCase();
    return {
      culture: item.culture,
      label: item.label || KNOWN[code]?.label || item.culture,
      rtl: typeof item.rtl === 'boolean' ? item.rtl : KNOWN[code]?.rtl ?? RTL_LANGUAGES.includes(code),
      font: typeof item.font === 'string' ? item.font : null,
      headingFont: typeof item.headingFont === 'string' ? item.headingFont : null,
      strings: typeof item.strings === 'string' ? item.strings : null
    };
  });
}

export function chooseLanguage(): PageLanguage {
  const list = languages();
  // A link from an email can name a language in another form than the host does, such as "ar" for "ar-IQ".
  const same = (one: string, other: string) => one.split('-')[0].toLowerCase() === other.split('-')[0].toLowerCase();
  const find = (culture: unknown) => typeof culture !== 'string' ? undefined
    : list.find((item) => item.culture.toLowerCase() === culture.toLowerCase()) ?? list.find((item) => same(item.culture, culture));
  const requested = find(state.query.get('lang'));
  if (requested) return requested;
  try {
    const saved = find(JSON.parse(localStorage.getItem('ShiftSettings') ?? 'null')?.Language?.CultureName);
    if (saved) return saved;
  } catch {}
  return list[0];
}

let fontsRegistered = false;

function registerFonts() {
  if (fontsRegistered || !('FontFace' in window)) return;
  fontsRegistered = true;
  for (const font of [...FONTS, ...(Array.isArray(state.config.fonts) ? state.config.fonts : [])]) {
    if (!font || typeof font.family !== 'string' || typeof font.src !== 'string') continue;
    const descriptors: FontFaceDescriptors = { display: 'swap' };
    if (font.weight !== undefined) descriptors.weight = String(font.weight);
    if (typeof font.style === 'string') descriptors.style = font.style;
    if (typeof font.unicodeRange === 'string') descriptors.unicodeRange = font.unicodeRange;
    document.fonts.add(new FontFace(font.family, 'url("' + encodeURI(font.src) + '")', descriptors));
  }
}

const fontStack = (family: string | null) => family ? '"' + family.replace(/["\\]/g, '') + '", ' : '';

async function dictionaryFor(language: PageLanguage): Promise<Record<string, string>> {
  const code = language.culture.split('-')[0].toLowerCase();
  let dictionary = ENGLISH;
  if (code !== 'en' && /^[a-z]{2,3}$/.test(code)) {
    try {
      dictionary = (await import(`./i18n/${code}.js`)).default;
    } catch {
      dictionary = {};
    }
  }
  const own = language.strings ? await loadJson(language.strings) : null;
  return own ? { ...dictionary, ...own } : dictionary;
}

export async function applyLanguage(language: PageLanguage, remember: boolean) {
  const dictionary = await dictionaryFor(language);
  state.language = language;
  state.dictionary = dictionary;
  registerFonts();
  const host = state.host;
  host.style.setProperty('--language-font', fontStack(language.font));
  host.style.setProperty('--language-heading-font', fontStack(language.headingFont ?? language.font));
  host.lang = language.culture;
  host.dir = language.rtl ? 'rtl' : 'ltr';
  // On Identity's own page the document is ours too: its language names the tab title's. An app keeps its own.
  if (!state.app) {
    document.documentElement.lang = host.lang;
    document.documentElement.dir = host.dir;
  }
  if (!remember) return;
  let settings: Record<string, unknown> = {};
  try {
    settings = JSON.parse(localStorage.getItem('ShiftSettings') ?? '{}') ?? {};
  } catch {}
  settings.Language = { CultureName: language.culture, Label: language.label, RTL: language.rtl };
  localStorage.setItem('ShiftSettings', JSON.stringify(settings));
}
