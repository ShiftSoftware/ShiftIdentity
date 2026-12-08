import { failed } from './account.ts';
import type { Context } from './context.ts';
import { type Response, field, getJson, postJson } from './http.ts';
import { deviceStateName, purposeName, refused, stepName } from './protocol.ts';
import type { DeviceResult } from './types.ts';

const DEVICE = '/api/identity/v2/device/';

export async function readDevice(context: Context, userCode: string): Promise<DeviceResult> {
  return answer(await getJson(context, DEVICE + encodeURIComponent(normalize(userCode))));
}

export async function approveDevice(context: Context, userCode: string, credentials: { username: string; password: string }): Promise<DeviceResult> {
  const { username, password } = credentials ?? {};
  if (typeof username !== 'string' || typeof password !== 'string') throw new TypeError('LoginJS: approveDevice needs { username, password } as strings.');
  return answer(await postJson(context, DEVICE + 'approve', { userCode: normalize(userCode), username: username.trim(), password }));
}

export async function denyDevice(context: Context, userCode: string): Promise<DeviceResult> {
  return answer(await postJson(context, DEVICE + 'deny', { userCode: normalize(userCode) }));
}

function normalize(userCode: string): string {
  if (typeof userCode !== 'string') throw new TypeError('LoginJS: the device code must be a string.');
  return userCode.replace(/[\s-]/g, '').toUpperCase();
}

function answer(response: Response): DeviceResult {
  const failure = failed(response);
  if (failure) return failure;
  const body = response.body;
  if (field(body, 'kind') === 'challenge') {
    const challenge = field(body, 'challenge');
    return { kind: 'stepRequired', step: stepName(field(challenge, 'step')), purpose: purposeName(field(challenge, 'purpose')), canContinue: false };
  }
  if (field(body, 'kind') !== 'deviceAuthorization') return refused('invalidGrant', body);
  const accountName = field(body, 'accountName');
  return {
    kind: 'device',
    userCode: String(field(body, 'userCode') ?? ''),
    clientName: String(field(body, 'clientDisplayName') ?? ''),
    accountName: typeof accountName === 'string' && accountName ? accountName : null,
    state: deviceStateName(field(body, 'state')),
    expiresAt: String(field(body, 'expiresAt') ?? '')
  };
}
