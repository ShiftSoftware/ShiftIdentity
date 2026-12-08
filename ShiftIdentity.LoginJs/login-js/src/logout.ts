import type { Context } from './context.ts';
import { cancelStep } from './login.ts';

export async function signOut(context: Context): Promise<void> {
  void cancelStep(context);
  context.endSession();
}
