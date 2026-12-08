import type { Context } from './context.ts';
import type { Unavailable } from './types.ts';

export interface Response {
  status: number;
  body: Record<string, unknown> | null;
  failure?: 'network' | 'timeout';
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

function parseObject(text: string): Record<string, unknown> | null {
  try {
    const value: unknown = JSON.parse(text);
    return value && typeof value === 'object' ? (value as Record<string, unknown>) : null;
  } catch {
    return null;
  }
}

export function field(value: unknown, name: string): any {
  if (!value || typeof value !== 'object') return undefined;
  const record = value as Record<string, unknown>;
  if (name in record) return record[name];
  const lower = name.toLowerCase();
  const key = Object.keys(record).find((candidate) => candidate.toLowerCase() === lower);
  return key === undefined ? undefined : record[key];
}

export function unavailable(response: Response): Unavailable {
  return response.status === 0
    ? { kind: 'temporarilyUnavailable', cause: response.failure ?? 'network' }
    : { kind: 'temporarilyUnavailable', cause: 'server', status: response.status };
}

export function isUnavailable(status: number): boolean {
  return status === 0 || status === 408 || status === 429 || status >= 500;
}
