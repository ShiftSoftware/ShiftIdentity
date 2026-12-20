// Tabs of one origin take turns. Waiting ends after a while, so a stuck tab never blocks the others.
export async function withLock<T>(name: string, waitMs: number, action: () => Promise<T>): Promise<T> {
  const locks = globalThis.navigator?.locks;
  if (!locks) return action();
  const waiting = new AbortController();
  const timer = setTimeout(() => waiting.abort(), waitMs);
  let granted = false;
  try {
    return await locks.request(name, { signal: waiting.signal }, () => {
      granted = true;
      clearTimeout(timer);
      return action();
    });
  } catch (error) {
    if (granted) throw error;
    return action();
  } finally {
    clearTimeout(timer);
  }
}
