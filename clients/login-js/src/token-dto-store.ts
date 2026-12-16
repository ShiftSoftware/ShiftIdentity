import type { TokenDTO } from './generated/identity.ts';
import { camelKeys, pascalKeys } from './lib/casing.ts';
import { onStorageChange } from './lib/browser.ts';
import { readCookie } from './lib/cookie.ts';
import { tokenPayload } from './lib/jwt.ts';
import type { KeyValueStorage, Session, SessionStore } from './types.ts';

const REFRESH_COOKIE = 'refresh-token';

export interface TokenDtoStoreOptions {
  storage?: KeyValueStorage;
  key?: string;
  cookieDomain?: string;
  now?: () => number;
}

// Another app on the cookie's domain signed in: its refresh token is enough to renew from.
function signedInElsewhere(refreshToken: string): Session {
  return { accessToken: '', accessExpiresAt: 0, refreshToken, refreshExpiresAt: null, userData: null };
}

export function tokenDtoStore(options: TokenDtoStoreOptions = {}): SessionStore {
  const storage = options.storage ?? globalThis.localStorage;
  const key = options.key ?? 'token';
  const cookieDomain = options.cookieDomain;
  const now = options.now ?? Date.now;
  // The expiry counted from the answer, which a wrong device clock does not move as it does the token's own exp.
  let written: { accessToken: string; expiresAt: number } | null = null;

  return {
    read(): Session | null {
      let dto: Partial<TokenDTO> | null = null;
      try {
        dto = camelKeys(JSON.parse(storage.getItem(key) ?? 'null'));
      } catch {}
      const cookie = cookieDomain ? readCookie(REFRESH_COOKIE) : null;
      const accessToken = dto?.token;
      const refreshToken = cookieDomain ? cookie : dto?.refreshToken;
      const flow = dto?.flow;
      if (typeof refreshToken !== 'string' || !refreshToken) return null;
      const restricted = flow !== undefined && flow !== null && flow !== 0 && String(flow).toLowerCase() !== 'none';
      const claims = typeof accessToken === 'string' && !restricted ? tokenPayload(accessToken) : null;
      if (typeof accessToken !== 'string' || typeof claims?.exp !== 'number' || claims.shift_schema !== '2') {
        return cookie && !accessToken ? signedInElsewhere(cookie) : null;
      }
      const cookieUser = cookie ? tokenPayload(cookie)?.sub : undefined;
      if (cookie && cookieUser && claims.sub && cookieUser !== claims.sub) return signedInElsewhere(cookie);
      return {
        accessToken,
        accessExpiresAt: written?.accessToken === accessToken ? written.expiresAt : claims.exp * 1000,
        refreshToken,
        refreshExpiresAt: null,
        userData: dto?.userData ?? null
      };
    },
    write(session: Session): void {
      written = { accessToken: session.accessToken, expiresAt: session.accessExpiresAt };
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
        UserData: pascalKeys(session.userData)
      }));
    },
    clear(): void {
      if (cookieDomain) document.cookie = REFRESH_COOKIE + '=;max-age=0;expires=Thu, 01 Jan 1970 00:00:00 GMT;domain=' + cookieDomain + ';path=/';
      storage.removeItem(key);
    },
    onOtherTabChange(listener: () => void): () => void {
      return onStorageChange(key, listener);
    }
  };
}
