import type { Context } from './context.ts';
import { completeMfa, signIn } from './login.ts';
import { signOut } from './logout.ts';
import { handleRedirect, signInWithPage } from './redirect.ts';
import { getToken } from './refresh.ts';
import { createSessionStore } from './session-store.ts';
import type { LoginClient, Options } from './types.ts';
import { createUserState } from './user.ts';

export type * from './types.ts';

export const version = '0.1.0';

export function create(options: Options): LoginClient {
  const { identityUrl, appId, storageKey = 'loginjs.session' } = options ?? ({} as Options);
  if (typeof identityUrl !== 'string' || !identityUrl) throw new TypeError('LoginJS: create needs identityUrl.');
  if (appId !== undefined && typeof appId !== 'string') throw new TypeError('LoginJS: appId must be a string.');

  const storage = options.storage ?? globalThis.localStorage;
  if (!storage) throw new TypeError('LoginJS: no localStorage here; pass a storage object.');
  const store = createSessionStore(storage, storageKey);
  const user = createUserState(store.read());

  const context: Context = {
    identityUrl: identityUrl.replace(/\/+$/, ''),
    pageUrl: (options.pageUrl ?? identityUrl).replace(/\/+$/, ''),
    appId,
    storage,
    redirectKey: storageKey + '.redirect',
    store,
    user,
    fetch: options.fetch ?? globalThis.fetch.bind(globalThis),
    now: options.now ?? Date.now,
    navigate: options.navigate ?? ((url) => globalThis.location.assign(url)),
    timeoutMs: 30000,
    skewMs: 60000,
    backoffInitialMs: 2000,
    backoffMaxMs: 60000,
    pendingMfa: null,
    refreshing: null,
    failures: 0,
    retryAt: 0,
    lastFailure: { kind: 'temporarilyUnavailable', cause: 'network' },
    generation: 0,
    startSession(session) {
      store.write(session);
      user.update(session);
    },
    endSession() {
      context.generation += 1;
      context.refreshing = null;
      context.failures = 0;
      context.retryAt = 0;
      store.clear();
      user.update(null);
    }
  };

  store.onOtherTabChange(() => user.update(store.read()));

  return {
    getUser: () => user.get(),
    onUserChange: (listener) => user.subscribe(listener),
    signIn: (credentials) => signIn(context, credentials),
    completeMfa: (code) => completeMfa(context, code),
    signInWithPage: (pageOptions) => signInWithPage(context, pageOptions),
    handleRedirect: (url) => handleRedirect(context, url),
    getToken: () => getToken(context),
    signOut: () => signOut(context)
  };
}

export default { create, version };
