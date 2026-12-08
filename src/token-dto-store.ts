import { field } from './http.ts';
import { tokenPayload } from './protocol.ts';
import type { KeyValueStorage, Session, SessionStore } from './types.ts';

const REFRESH_COOKIE = 'refresh-token';

export interface TokenDtoStoreOptions {
  storage?: KeyValueStorage;
  key?: string;
  cookieDomain?: string;
  now?: () => number;
}

export function tokenDtoStore(options: TokenDtoStoreOptions = {}): SessionStore {
  const storage = options.storage ?? globalThis.localStorage;
  const key = options.key ?? 'token';
  const cookieDomain = options.cookieDomain;
  const now = options.now ?? Date.now;

  return {
    read(): Session | null {
      let dto: unknown = null;
      try {
        dto = JSON.parse(storage.getItem(key) ?? 'null');
      } catch {
        return null;
      }
      const accessToken = field(dto, 'token');
      const refreshToken = cookieDomain ? readCookie(REFRESH_COOKIE) : field(dto, 'refreshToken');
      const flow = field(dto, 'flow');
      if (typeof accessToken !== 'string' || !accessToken || typeof refreshToken !== 'string' || !refreshToken) return null;
      if (flow !== undefined && flow !== null && flow !== 0 && String(flow).toLowerCase() !== 'none') return null;
      const claims = tokenPayload(accessToken);
      if (!claims || typeof claims.exp !== 'number') return null;
      return {
        accessToken,
        accessExpiresAt: claims.exp * 1000,
        refreshToken,
        refreshExpiresAt: null,
        userData: field(dto, 'userData') ?? null,
        source: claims.shift_schema === '2' ? 'v2' : 'app'
      };
    },
    write(session: Session): void {
      const refreshLifetime = session.refreshExpiresAt === null ? null : Math.max(0, Math.round((session.refreshExpiresAt - now()) / 1000));
      if (cookieDomain) {
        document.cookie = REFRESH_COOKIE + '=' + session.refreshToken + ';' +
          (refreshLifetime === null ? '' : 'max-age=' + refreshLifetime + ';') + 'domain=' + cookieDomain + ';path=/';
      }
      storage.setItem(key, JSON.stringify({
        Token: session.accessToken,
        TokenLifeTimeInSeconds: Math.max(0, Math.round((session.accessExpiresAt - now()) / 1000)),
        RefreshToken: session.refreshToken,
        RefreshTokenLifeTimeInSeconds: refreshLifetime,
        Flow: 0,
        UserData: pascalCase(session.userData)
      }));
    },
    clear(): void {
      if (cookieDomain) document.cookie = REFRESH_COOKIE + '=;max-age=0;expires=Thu, 01 Jan 1970 00:00:00 GMT;domain=' + cookieDomain + ';path=/';
      storage.removeItem(key);
    },
    onOtherTabChange(listener: () => void): () => void {
      if (typeof window === 'undefined') return () => {};
      const handle = (event: StorageEvent) => {
        if (event.key === key || event.key === null) listener();
      };
      window.addEventListener('storage', handle);
      return () => window.removeEventListener('storage', handle);
    }
  };
}

function readCookie(name: string): string | null {
  if (typeof document === 'undefined') return null;
  const prefix = name + '=';
  const item = document.cookie.split(';').map((part) => part.trim()).find((part) => part.startsWith(prefix));
  return item ? item.slice(prefix.length) : null;
}

function pascalCase(value: unknown): unknown {
  if (Array.isArray(value)) return value.map(pascalCase);
  if (!value || typeof value !== 'object') return value;
  return Object.fromEntries(Object.entries(value).map(([name, item]) =>
    [name.toLowerCase() === 'id' ? 'ID' : name.charAt(0).toUpperCase() + name.slice(1), pascalCase(item)]));
}
