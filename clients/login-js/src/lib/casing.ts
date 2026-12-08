// Hosts answer in camelCase or, with ShiftEntity.Web's settings, in PascalCase. This is System.Text.Json's camelCase
// rule, so the keys match the generated types either way.
export function camelKeys(value: unknown): any {
  if (Array.isArray(value)) return value.map(camelKeys);
  if (!value || typeof value !== 'object') return value;
  return Object.fromEntries(Object.entries(value).map(([name, item]) => [camelName(name), camelKeys(item)]));
}

function camelName(name: string): string {
  const isUpper = (char: string | undefined) => char !== undefined && char !== char.toLowerCase();
  if (!isUpper(name[0])) return name;
  const chars = [...name];
  for (let i = 0; i < chars.length; i++) {
    if (i === 1 && !isUpper(chars[i])) break;
    if (i > 0 && i + 1 < chars.length && !isUpper(chars[i + 1])) {
      if (chars[i + 1] === ' ') chars[i] = chars[i].toLowerCase();
      break;
    }
    chars[i] = chars[i].toLowerCase();
  }
  return chars.join('');
}

export function pascalKeys(value: unknown): unknown {
  if (Array.isArray(value)) return value.map(pascalKeys);
  if (!value || typeof value !== 'object') return value;
  return Object.fromEntries(Object.entries(value).map(([name, item]) =>
    [name.toLowerCase() === 'id' ? 'ID' : name.charAt(0).toUpperCase() + name.slice(1), pascalKeys(item)]));
}
