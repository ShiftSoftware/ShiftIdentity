import type { Context } from './context.ts';
import { IdentityV2Routes } from './generated/identity.ts';
import { postJson, v2 } from './http.ts';
import { cancelStep } from './login.ts';

export async function signOut(context: Context): Promise<void> {
  void cancelStep(context);
  const refreshToken = context.store.read()?.refreshToken;
  context.endSession();
  // Best effort: the route exists only on a server that rotates refresh tokens, and any other answer is no reason to
  // stay signed in here.
  if (refreshToken) {
    await postJson(context, v2(IdentityV2Routes.logout), { refreshToken }, undefined, { timeoutMs: context.signOutTimeoutMs, keepalive: true });
  }
}
