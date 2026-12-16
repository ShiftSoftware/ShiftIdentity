import type { Context } from './context.ts';
import { getToken } from './refresh.ts';
import type { Visibility } from './types.ts';

const CHECK_MS = 60000;
// With a wrong device clock a new token can look expired at once.
const MIN_GAP_MS = 30000;

export interface AutoRefreshSettings {
  beforeExpiry: boolean;
  everyMs: number | null;
  visibility: Visibility;
}

export function startAutoRefresh(context: Context, { beforeExpiry, everyMs, visibility }: AutoRefreshSettings) {
  let timer: ReturnType<typeof setTimeout> | undefined;
  let accessToken = context.store.read()?.accessToken;
  let renewedAt = -Infinity;
  let triedAt = -Infinity;
  let stopped = false;

  const dueAt = (accessExpiresAt: number) => {
    const beforeExpiryAt = beforeExpiry ? Math.max(accessExpiresAt - context.skewMs, triedAt + MIN_GAP_MS) : Infinity;
    const intervalAt = everyMs === null ? Infinity : Math.max(renewedAt, triedAt) + everyMs;
    return Math.max(Math.min(beforeExpiryAt, intervalAt), context.retryAt);
  };

  function schedule(): void {
    clearTimeout(timer);
    if (stopped || !visibility.isVisible() || (!beforeExpiry && everyMs === null)) return;
    const session = context.store.read();
    if (!session) return;
    if (session.accessToken !== accessToken) {
      accessToken = session.accessToken;
      renewedAt = context.now();
    }
    timer = setTimeout(check, Math.min(Math.max(dueAt(session.accessExpiresAt) - context.now(), 0), CHECK_MS));
    (timer as { unref?: () => void }).unref?.();
  }

  async function check(): Promise<void> {
    if (stopped || !visibility.isVisible()) return;
    context.adopt(context.store.read());
    const session = context.store.read();
    if (session && context.now() >= dueAt(session.accessExpiresAt)) {
      triedAt = context.now();
      try {
        await getToken(context, { renew: true });
      } catch {}
      if (context.failures > 0) triedAt = -Infinity;
    }
    schedule();
  }

  const stopWatching = visibility.onChange(() => {
    if (visibility.isVisible()) void check();
    else clearTimeout(timer);
  });
  schedule();

  return {
    sessionChanged: schedule,
    stop(): void {
      stopped = true;
      clearTimeout(timer);
      stopWatching();
    }
  };
}
