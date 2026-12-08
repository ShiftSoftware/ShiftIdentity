import type { Context } from './context.ts';
import { IdentityV2Routes } from './generated/identity.ts';
import type { Unavailable } from './types.ts';

export interface Response {
  status: number;
  body: unknown;
  failure?: 'network' | 'timeout';
}

export function v2(route: string, values: Record<string, string> = {}): string {
  return '/' + IdentityV2Routes.base + '/' + route.replace(/\{(\w+)[^}]*\}/g, (_, name: string) => encodeURIComponent(values[name] ?? ''));
}

export function postJson(context: Context, path: string, body: unknown, headers?: Record<string, string>): Promise<Response> {
  return send(context, 'POST', path, body, headers);
}

export function getJson(context: Context, path: string, headers?: Record<string, string>): Promise<Response> {
  return send(context, 'GET', path, undefined, headers);
}

async function send(context: Context, method: string, path: string, body: unknown, headers?: Record<string, string>): Promise<Response> {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), context.timeoutMs);
  try {
    const response = await context.fetch(context.identityUrl + path, {
      method,
      headers: { ...(body === undefined ? {} : { 'Content-Type': 'application/json' }), Accept: 'application/json', ...headers },
      body: body === undefined ? undefined : JSON.stringify(body),
      signal: controller.signal
    });
    return { status: response.status, body: parseObject(await response.text()) };
  } catch {
    return { status: 0, body: null, failure: controller.signal.aborted ? 'timeout' : 'network' };
  } finally {
    clearTimeout(timer);
  }
}

function parseObject(text: string): unknown {
  try {
    const value: unknown = JSON.parse(text);
    return value && typeof value === 'object' ? camelKeys(value) : null;
  } catch {
    return null;
  }
}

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

export function unavailable(response: Response): Unavailable {
  return response.status === 0
    ? { kind: 'temporarilyUnavailable', cause: response.failure ?? 'network' }
    : { kind: 'temporarilyUnavailable', cause: 'server', status: response.status };
}

export function isUnavailable(status: number): boolean {
  return status === 0 || status === 408 || status === 429 || status >= 500;
}
