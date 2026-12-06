import { readFileSync, writeFileSync, mkdirSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const repo = join(dirname(fileURLToPath(import.meta.url)), '..');
const page = join(repo, 'ShiftIdentity.Dashboard.Blazor', 'wwwroot', 'login');
const resources = process.argv[2] ?? join(repo, '..', 'ShiftFrameworkLocalization', 'ShiftSoftwareLocalization', 'Identity');
const languages = { ar: 'Resource.ar-IQ.resx', ku: 'Resource.ku.resx', ru: 'Resource.ru.resx' };
const pageOnly = {
  'Use another account': { ar: 'استخدام حساب آخر', ku: 'هەژمارێکی تر بەکاربهێنە', ru: 'Использовать другую учётную запись' },
  'Signed in as {0}': { ar: 'تم تسجيل الدخول باسم {0}', ku: 'چوویتە ژوورەوە وەک {0}', ru: 'Вы вошли как {0}' }
};

const decode = (text) => text.replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&quot;/g, '"').replace(/&apos;/g, "'").replace(/&amp;/g, '&');
function readResx(file) {
  const entries = new Map();
  const xml = readFileSync(join(resources, file), 'utf8');
  for (const match of xml.matchAll(/<data name="([^"]*)"[^>]*>\s*<value>([\s\S]*?)<\/value>/g)) entries.set(decode(match[1]), decode(match[2]));
  return entries;
}

const html = readFileSync(join(page, 'index.html'), 'utf8');
const script = readFileSync(join(page, 'login.js'), 'utf8');
const strings = new Set();
for (const match of html.matchAll(/data-(?:t|label)="([^"]+)"/g)) strings.add(decode(match[1]));
for (const match of script.matchAll(/'((?:[^'\\\n]|\\.)*)'|"((?:[^"\\\n]|\\.)*)"/g)) {
  const value = (match[1] ?? match[2]).replace(/\\'/g, "'");
  if (/^[A-Z{].*[a-z]/.test(value) && value.includes(' ') && !/^M[\d.]/.test(value)) strings.add(value);
}

const english = readResx('Resource.resx');
const missing = [...strings].filter((text) => !english.has(text) && !pageOnly[text]);
mkdirSync(join(page, 'i18n'), { recursive: true });
for (const [code, file] of Object.entries(languages)) {
  const translated = readResx(file);
  const dictionary = {};
  for (const text of [...strings, 'Login', 'Show', 'Hide'].sort()) {
    const value = pageOnly[text]?.[code] ?? translated.get(text);
    if (value && value !== text) dictionary[text] = value;
  }
  writeFileSync(join(page, 'i18n', code + '.json'), JSON.stringify(dictionary, null, 1) + '\n');
  console.log(code, Object.keys(dictionary).length, 'of', strings.size);
}
console.log('Not in the resources yet (shown in English):\n' + missing.map((text) => '  ' + text).join('\n'));
