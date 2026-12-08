import { failed } from './account.ts';
import type { Context } from './context.ts';
import type { ApproveDeviceRequest, AuthOutcome, DeviceUserCodeRequest } from './generated/identity.ts';
import { IdentityV2Routes } from './generated/identity.ts';
import type { Response } from './http.ts';
import { getJson, postJson, v2 } from './http.ts';
import { deviceStateName, purposeName, refused, stepName } from './protocol.ts';
import type { DeviceResult } from './types.ts';

export async function readDevice(context: Context, userCode: string): Promise<DeviceResult> {
  return answer(await getJson(context, v2(IdentityV2Routes.device, { userCode: normalize(userCode) })));
}

export async function approveDevice(context: Context, userCode: string, credentials: { username: string; password: string }): Promise<DeviceResult> {
  const { username, password } = credentials ?? {};
  if (typeof username !== 'string' || typeof password !== 'string') throw new TypeError('LoginJS: approveDevice needs { username, password } as strings.');
  const request: ApproveDeviceRequest = { userCode: normalize(userCode), username: username.trim(), password };
  return answer(await postJson(context, v2(IdentityV2Routes.deviceApprove), request));
}

export async function denyDevice(context: Context, userCode: string): Promise<DeviceResult> {
  const request: DeviceUserCodeRequest = { userCode: normalize(userCode) };
  return answer(await postJson(context, v2(IdentityV2Routes.deviceDeny), request));
}

function normalize(userCode: string): string {
  if (typeof userCode !== 'string') throw new TypeError('LoginJS: the device code must be a string.');
  return userCode.replace(/[\s-]/g, '').toUpperCase();
}

function answer(response: Response): DeviceResult {
  const failure = failed(response);
  if (failure) return failure;
  const body = response.body as AuthOutcome | null;
  if (body?.kind === 'challenge') {
    return { kind: 'stepRequired', step: stepName(body.challenge?.step), purpose: purposeName(body.challenge?.purpose), canContinue: false };
  }
  if (body?.kind !== 'deviceAuthorization') return refused('invalidGrant', body);
  return {
    kind: 'device',
    userCode: String(body.userCode ?? ''),
    clientName: String(body.clientDisplayName ?? ''),
    accountName: typeof body.accountName === 'string' && body.accountName ? body.accountName : null,
    state: deviceStateName(body.state),
    expiresAt: String(body.expiresAt ?? '')
  };
}
