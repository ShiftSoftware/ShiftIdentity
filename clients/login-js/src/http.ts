import type { Context } from './context.ts';
import { IdentityV2Routes } from './generated/identity.ts';
import { camelKeys } from './lib/casing.ts';
import type { Unavailable } from './types.ts';

export interface Response {
  status: number;
  body: unknown;
  failure?: 'network' | 'timeout';
}

export function v2(route: string, values: Record<string, string> = {}): string {
  return '/' + IdentityV2Routes.base + '/' + route.replace(/\{(\w+)[^}]*\}/g, (_, name: string) => encodeURIComponent(values[name] ?? ''));
}

export interface SendOptions {
  timeoutMs?: number;
  keepalive?: boolean;
}

export function postJson(context: Context, path: string, body: unknown, headers?: Record<string, string>, options?: SendOptions): Promise<Response> {
  return send(context, 'POST', path, body, headers, options);
}

export function getJson(context: Context, path: string, headers?: Record<string, string>): Promise<Response> {
  return send(context, 'GET', path, undefined, headers);
}

async function send(context: Context, method: string, path: string, body: unknown, headers?: Record<string, string>, options?: SendOptions): Promise<Response> {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), options?.timeoutMs ?? context.timeoutMs);
  try {
    const response = await context.fetch(context.identityUrl + path, {
      method,
      headers: { ...(body === undefined ? {} : { 'Content-Type': 'application/json' }), Accept: 'application/json', ...headers },
      body: body === undefined ? undefined : JSON.stringify(body),
      signal: controller.signal,
      ...(options?.keepalive ? { keepalive: true } : {})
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

export function unavailable(response: Response): Unavailable {
  return response.status === 0
    ? { kind: 'temporarilyUnavailable', cause: response.failure ?? 'network' }
    : { kind: 'temporarilyUnavailable', cause: 'server', status: response.status };
}

export function isUnavailable(status: number): boolean {
  return status === 0 || status === 408 || status === 429 || status >= 500;
}
