import { isSession } from './session-store.ts';
import type { AsyncKeyValueStorage, Session, SessionStore } from './types.ts';

export interface AsyncSessionStore extends SessionStore {
  ready: Promise<void>;
  saved(): Promise<void>;
}

// Reads stay synchronous: the session lives in memory, is loaded once, and every change is saved in order.
export function createAsyncSessionStore(storage: AsyncKeyValueStorage, key: string, first: Promise<string | null>): AsyncSessionStore {
  let session: Session | null = null;
  let saving: Promise<void> = Promise.resolve();
  const save = (action: () => Promise<void>) => {
    saving = saving.then(action).catch((error) => console.error('LoginJS: the session could not be saved. It ends when the app closes.', error));
  };
  return {
    ready: first.then((text) => {
      const value: unknown = JSON.parse(text ?? 'null');
      if (isSession(value)) session = value;
    }).catch(() => {}),
    saved: () => saving,
    read: () => session,
    write(next) {
      session = next;
      save(() => storage.setItem(key, JSON.stringify(next)));
    },
    clear() {
      session = null;
      save(() => storage.removeItem(key));
    }
  };
}
