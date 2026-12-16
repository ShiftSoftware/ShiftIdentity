import { onStorageChange } from './lib/browser.ts';
import type { KeyValueStorage, Session } from './types.ts';

export function isSession(value: any): value is Session {
  return !!value && typeof value === 'object' &&
    typeof value.accessToken === 'string' && value.accessToken !== '' &&
    typeof value.refreshToken === 'string' && value.refreshToken !== '' &&
    Number.isFinite(value.accessExpiresAt) &&
    (value.refreshExpiresAt === null || Number.isFinite(value.refreshExpiresAt));
}

export function createSessionStore(storage: KeyValueStorage, key: string) {
  return {
    read(): Session | null {
      try {
        const value = JSON.parse(storage.getItem(key) ?? 'null');
        return isSession(value) ? value : null;
      } catch {
        return null;
      }
    },
    write(session: Session): void {
      storage.setItem(key, JSON.stringify(session));
    },
    clear(): void {
      storage.removeItem(key);
    },
    onOtherTabChange(listener: () => void): () => void {
      return onStorageChange(key, listener);
    }
  };
}
