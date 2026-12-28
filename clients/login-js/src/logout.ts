import type { Context } from './context.ts';
import { IdentityV2Routes } from './generated/identity.ts';
import { postJson, v2 } from './http.ts';
import { cancelStep } from './login.ts';
import { markSignedOut } from './signed-out.ts';

export async function signOut(context: Context): Promise<void> {
  void cancelStep(context);
  context.signOuts += 1;
  context.windowAttempt?.cancel();
  const refreshToken = context.store.read()?.refreshToken;
  // Both before the session ends, because an app can open Identity's page as soon as it does. Without the verifier, a page
  // opened before this sign-out cannot bring the user back.
  const written = Promise.allSettled([markSignedOut(context), dropPageSignIn(context)]);
  context.endSession();
  // Best effort: the route exists only on a server that rotates refresh tokens, and any other answer is no reason to
  // stay signed in here.
  if (refreshToken) {
    await postJson(context, v2(IdentityV2Routes.logout), { refreshToken }, undefined, { timeoutMs: context.signOutTimeoutMs, keepalive: true });
  }
  await written;
}

const dropPageSignIn = async (context: Context) => context.storage.removeItem(context.redirectKey);
