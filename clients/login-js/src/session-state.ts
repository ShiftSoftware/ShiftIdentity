import { readCookie } from './lib/cookie.ts';
import { tokenPayload } from './lib/jwt.ts';
import { sharedSignOut } from './signed-out.ts';
import type { KeyValueStorage, Session, SessionChange } from './types.ts';
import { userFromSession } from './user.ts';

// A session that is gone says nothing about why. The tab or app whose renewal Identity refused leaves the time here, and
// a sign-out or a new session removes it. Without it, a session that is gone is taken as signed out: that is what a
// sign-out leaves behind, and also a version before this one or an app that removes the token by itself.
const COOKIE = 'identity-session-ended';
const COOKIE_SECONDS = 30 * 24 * 60 * 60;

interface Place {
  now: () => number;
  key: string;
  cookieDomain: string | undefined;
  /** Null when no other tab can share the session. */
  storage: KeyValueStorage | null;
}

function leave(place: Place, value: string | null): void {
  try {
    if (place.cookieDomain) {
      document.cookie = COOKIE + '=' + (value ?? '') + ';max-age=' + (value === null ? 0 : COOKIE_SECONDS) + ';domain=' + place.cookieDomain + ';path=/';
    } else if (value === null) {
      place.storage?.removeItem(place.key);
    } else {
      place.storage?.setItem(place.key, value);
    }
  } catch {}
}

function left(place: Place): number {
  try {
    return Number((place.cookieDomain ? readCookie(COOKIE) : place.storage?.getItem(place.key)) ?? NaN);
  } catch {
    return NaN;
  }
}

export function createSessionState(place: Place) {
  // unconfirmed: the page started with a session whose access token had run out. Nobody has used the page with it yet, so
  // when Identity refuses it, the user is signed out, and not in the middle of something.
  let state: SessionChange['state'] | 'unconfirmed' = 'signedOut';
  let userId = '';
  let accessToken: string | null = null;
  let usableAt = place.now();
  let refreshEndsAt = Infinity;
  let endedHere: { at: number; reason: string } | null = null;
  const listeners = new Set<(change: SessionChange) => void>();

  const change = (next: SessionChange): void => {
    if (next.state === state && (next.state === 'signedOut' || next.userId === userId)) return;
    state = next.state;
    if (next.state !== 'signedOut') userId = next.userId;
    for (const listener of [...listeners]) listener(next);
  };
  const gone = (reason: string | null): void => {
    if (state === 'signedIn' && reason !== null) change({ state: 'ended', userId, reason });
    else if (state !== 'ended' || reason === null) change({ state: 'signedOut' });
  };

  const look = (session: Session): void => {
    accessToken = session.accessToken;
    refreshEndsAt = session.refreshExpiresAt ?? (tokenPayload(session.refreshToken)?.exp ?? Infinity) * 1000;
  };
  // The browser removes the shared cookie by itself when the refresh token's time is over, and nobody is there to say so.
  // The cookie's time is in whole seconds.
  const ranOut = (): boolean => !!place.cookieDomain && place.now() + 1000 >= refreshEndsAt && !sharedSignOut();

  const usable = (session: Session): boolean => session.accessToken !== '' && session.accessExpiresAt > place.now();

  return {
    /** This page has no user, and is not waiting for one to come back. */
    signedOut: (): boolean => state === 'signedOut',
    /** The access token of the last session that this page looked at. */
    accessToken: (): string | null => accessToken,
    start(session: Session | null): void {
      if (!session) return;
      look(session);
      state = usable(session) ? 'signedIn' : 'unconfirmed';
      if (state === 'signedIn') userId = userFromSession(session)!.id;
    },
    update(session: Session | null): void {
      if (session) {
        look(session);
        if (!usable(session)) return;
        usableAt = place.now();
        endedHere = null;
        change({ state: 'signedIn', userId: userFromSession(session)!.id });
        return;
      }
      accessToken = null;
      if (state === 'signedOut') return;
      const endedAt = place.cookieDomain || place.storage ? left(place) : endedHere?.at ?? NaN;
      gone(endedAt >= usableAt ? endedHere?.reason ?? 'endedElsewhere' : ranOut() ? 'refreshTokenExpired' : null);
    },
    /** Identity refused the session, or it cannot be used until the account does a step. The next update tells it. */
    end(reason: string): void {
      endedHere = { at: place.now(), reason };
      leave(place, String(endedHere.at));
    },
    /** A new session or a sign-out: an earlier end says nothing about what comes next. */
    forgetEnd(): void {
      endedHere = null;
      leave(place, null);
    },
    subscribe(listener: (change: SessionChange) => void): () => void {
      if (typeof listener !== 'function') throw new TypeError('LoginJS: onSessionChange needs a function.');
      listeners.add(listener);
      return () => { listeners.delete(listener); };
    }
  };
}
