// Builds src/auth-pages/i18n from the ShiftFrameworkLocalization Identity resources.
// Usage: node automation/auth-pages-strings.mjs [page index.html] [resources folder]
import { readFileSync, readdirSync, writeFileSync, mkdirSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const repo = join(dirname(fileURLToPath(import.meta.url)), '..');
const source = join(repo, 'src', 'auth-pages');
const html = process.argv[2] ?? join(repo, '..', '..', 'ShiftIdentity.Dashboard.Blazor', 'wwwroot', 'auth', 'index.html');
const resources = process.argv[3] ?? join(repo, '..', '..', '..', 'ShiftFrameworkLocalization', 'ShiftSoftwareLocalization', 'Identity');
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

const strings = new Set(['Login', 'Show', 'Hide']);
for (const match of readFileSync(html, 'utf8').matchAll(/data-(?:t|label)="([^"]+)"/g)) strings.add(decode(match[1]));
for (const file of readdirSync(source).filter((name) => name.endsWith('.ts'))) {
  const script = readFileSync(join(source, file), 'utf8');
  for (const match of script.matchAll(/'((?:[^'\\\n]|\\.)*)'|"((?:[^"\\\n]|\\.)*)"/g)) {
    const value = (match[1] ?? match[2]).replace(/\\'/g, "'");
    if (/^[A-Z{].*[a-z]/.test(value) && value.includes(' ')) strings.add(value);
  }
}

const english = readResx('Resource.resx');
mkdirSync(join(source, 'i18n'), { recursive: true });
for (const [code, file] of Object.entries(languages)) {
  const translated = readResx(file);
  const dictionary = {};
  for (const text of [...strings].sort()) {
    const value = pageOnly[text]?.[code] ?? translated.get(text);
    if (value && value !== text) dictionary[text] = value;
  }
  const body = 'const strings: Record<string, string> = ' + JSON.stringify(dictionary, null, 2) + ';\n\nexport default strings;\n';
  writeFileSync(join(source, 'i18n', code + '.ts'), body);
  console.log(code, Object.keys(dictionary).length, 'of', strings.size);
}
const missing = [...strings].filter((text) => !english.has(text) && !pageOnly[text]);
console.log('Not in the resources yet (shown in English):\n' + missing.map((text) => '  ' + text).join('\n'));
