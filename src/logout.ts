import type { Context } from './context.ts';
import { cancelPendingMfa } from './login.ts';

export async function signOut(context: Context): Promise<void> {
  cancelPendingMfa(context);
  context.endSession();
}
