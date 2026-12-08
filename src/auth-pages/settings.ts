import { state } from './state.ts';
import type { PageConfig, PageLanguage } from './state.ts';

const RTL_LANGUAGES = ['ar', 'ku', 'ckb', 'fa', 'he', 'ur'];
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
  const list = Array.isArray(configured) && configured.length ? configured : [{ culture: 'en-US', label: 'English' }];
  return list.filter((item) => item && typeof item.culture === 'string').map((item: any) => ({
    culture: item.culture,
    label: item.label || item.culture,
    rtl: typeof item.rtl === 'boolean' ? item.rtl : RTL_LANGUAGES.includes(item.culture.split('-')[0].toLowerCase()),
    font: typeof item.font === 'string' ? item.font : null,
    headingFont: typeof item.headingFont === 'string' ? item.headingFont : null,
    strings: typeof item.strings === 'string' ? item.strings : null
  }));
}

export function chooseLanguage(): PageLanguage {
  const list = languages();
  const find = (culture: unknown) => typeof culture === 'string' ? list.find((item) => item.culture.toLowerCase() === culture.toLowerCase()) : undefined;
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
  if (fontsRegistered || !Array.isArray(state.config.fonts) || !('FontFace' in window)) return;
  fontsRegistered = true;
  for (const font of state.config.fonts) {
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
  const html = document.documentElement;
  html.style.setProperty('--language-font', fontStack(language.font));
  html.style.setProperty('--language-heading-font', fontStack(language.headingFont ?? language.font));
  html.lang = language.culture;
  html.dir = language.rtl ? 'rtl' : 'ltr';
  if (!remember) return;
  let settings: Record<string, unknown> = {};
  try {
    settings = JSON.parse(localStorage.getItem('ShiftSettings') ?? '{}') ?? {};
  } catch {}
  settings.Language = { CultureName: language.culture, Label: language.label, RTL: language.rtl };
  localStorage.setItem('ShiftSettings', JSON.stringify(settings));
}
