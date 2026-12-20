import { completeEmailVerification, completePasswordReset, openSecurityLink, requestEmailVerification, requestPasswordReset } from './account.ts';
import { createAppCode } from './app-code.ts';
import { createAsyncSessionStore } from './async-session-store.ts';
import { startAutoRefresh } from './auto-refresh.ts';
import type { Context } from './context.ts';
import { approveDevice, denyDevice, readDevice } from './device.ts';
import { authFetch, TokenError } from './fetch.ts';
import { openPage, pageVisibility, webCrypto } from './lib/browser.ts';
import { cancelStep, changePassword, completeMfa, confirmAuthenticator, confirmPassword, recoverAuthenticator, signIn } from './login.ts';
import { signOut } from './logout.ts';
import { getProviders, handleProviderReturn, signInWithProvider } from './providers.ts';
import { handleRedirect, signInWithPage } from './redirect.ts';
import { getToken } from './refresh.ts';
import { createSessionStore } from './session-store.ts';
import { tokenDtoStore } from './token-dto-store.ts';
import type { AsyncKeyValueStorage, BlazorRef, KeyValueStorage, LoginClient, Options, SessionStore, User } from './types.ts';
import { createUserState } from './user.ts';

export type * from './types.ts';
export { TokenError, tokenDtoStore };

export const version = '0.3.0';

// The session that ShiftIdentity's Blazor apps on this address keep: their signed-in users stay signed in here.
function sharedStore(storage: KeyValueStorage, options: Options, earlierKey: string): SessionStore {
  const store = tokenDtoStore({ storage, cookieDomain: options.cookieDomain, now: options.now });
  // Until 0.3.0 the session was kept under this key.
  const earlier = createSessionStore(storage, earlierKey);
  const session = earlier.read();
  if (session && !(options.cookieDomain && store.read())) store.write(session);
  earlier.clear();
  return store;
}

export function create(options: Options): LoginClient {
  const { identityUrl, appId, language, cookieDomain, storageKey = 'loginjs.session' } = options ?? ({} as Options);
  if (typeof identityUrl !== 'string' || !identityUrl) throw new TypeError('LoginJS: create needs identityUrl.');
  if (appId !== undefined && typeof appId !== 'string') throw new TypeError('LoginJS: appId must be a string.');
  if (language !== undefined && typeof language !== 'string') throw new TypeError('LoginJS: language must be a string.');

  if (cookieDomain !== undefined && (options.storageKey !== undefined || options.sessionStore)) {
    throw new TypeError('LoginJS: cookieDomain shares the session of the Blazor apps; it does not go with storageKey or sessionStore.');
  }

  const everySeconds = options.refresh?.everySeconds;
  if (everySeconds !== undefined && !(everySeconds >= 10)) throw new TypeError('LoginJS: refresh.everySeconds must be at least 10.');

  const storage = options.storage ?? globalThis.localStorage;
  if (!storage) throw new TypeError('LoginJS: no localStorage here; pass a storage object.');
  const saved = options.sessionStore ? null : storage.getItem(storageKey);
  const asyncStore = saved && typeof saved !== 'string' ? createAsyncSessionStore(storage as AsyncKeyValueStorage, storageKey, saved) : null;
  const store = options.sessionStore ?? asyncStore ?? (options.storageKey === undefined
    ? sharedStore(storage as KeyValueStorage, options, storageKey)
    : createSessionStore(storage as KeyValueStorage, storageKey));
  const user = createUserState(store.read());
  let autoRefresh: ReturnType<typeof startAutoRefresh> | null = null;
  let disposed = false;

  const context: Context = {
    identityUrl: identityUrl.replace(/\/+$/, ''),
    pageUrl: (options.pageUrl ?? identityUrl).replace(/\/+$/, ''),
    appId,
    language,
    storage,
    redirectKey: storageKey + '.redirect',
    providerKey: storageKey + '.provider',
    store,
    user,
    fetch: options.fetch ?? globalThis.fetch.bind(globalThis),
    now: options.now ?? Date.now,
    navigate: options.navigate ?? openPage,
    crypto: options.crypto ?? webCrypto,
    lockName: storageKey + '.refresh',
    timeoutMs: 30000,
    firstRefreshTimeoutMs: 7000,
    signOutTimeoutMs: 3000,
    skewMs: 60000,
    backoffInitialMs: 2000,
    backoffMaxMs: 60000,
    pending: null,
    refreshing: null,
    failures: 0,
    retryAt: 0,
    lastFailure: { kind: 'temporarilyUnavailable', cause: 'network' },
    generation: 0,
    startSession(session) {
      // Something else on the page, such as Blazor, may have ended the last session: say so before the new one starts.
      if (!store.read()) context.adopt(null);
      store.write(session);
      context.adopt(session);
    },
    endSession() {
      context.generation += 1;
      context.refreshing = null;
      context.failures = 0;
      context.retryAt = 0;
      store.clear();
      context.adopt(null);
    },
    adopt(session) {
      user.update(session);
      autoRefresh?.sessionChanged();
    }
  };

  const start = () => {
    if (disposed) return;
    user.update(store.read());
    autoRefresh = startAutoRefresh(context, {
      beforeExpiry: options.refresh?.beforeExpiry !== false,
      everyMs: everySeconds === undefined ? null : everySeconds * 1000,
      visibility: options.visibility ?? pageVisibility
    });
  };
  const ready = asyncStore ? asyncStore.ready.then(start) : Promise.resolve();
  if (!asyncStore) start();
  const stopListening = store.onOtherTabChange?.(() => context.adopt(store.read()));

  // With asynchronous storage every call waits for the stored session first, and ends when its changes are saved.
  const run = <T>(action: () => Promise<T>): Promise<T> => asyncStore
    ? ready.then(action).then(async (result) => {
      await asyncStore.saved();
      return result;
    })
    : action();

  return {
    ready,
    getUser: () => user.get(),
    onUserChange: (listener: ((user: User | null) => void) | BlazorRef, method?: string) =>
      user.subscribe(typeof listener === 'object' && method
        ? (value) => { listener.invokeMethodAsync(method, value).catch(() => {}); }
        : listener as (user: User | null) => void),
    signIn: (credentials) => run(() => signIn(context, credentials)),
    completeMfa: (code) => run(() => completeMfa(context, code)),
    confirmPassword: (password) => run(() => confirmPassword(context, password)),
    changePassword: (newPassword) => run(() => changePassword(context, newPassword)),
    confirmAuthenticator: (code) => run(() => confirmAuthenticator(context, code)),
    recoverAuthenticator: (details) => run(() => recoverAuthenticator(context, details)),
    cancelStep: () => run(() => cancelStep(context)),
    getProviders: () => run(() => getProviders(context)),
    signInWithProvider: (provider, providerOptions) => run(() => signInWithProvider(context, provider, providerOptions)),
    handleProviderReturn: (url) => run(() => handleProviderReturn(context, url)),
    requestPasswordReset: (identifier) => run(() => requestPasswordReset(context, identifier)),
    requestEmailVerification: (identifier) => run(() => requestEmailVerification(context, identifier)),
    openSecurityLink: (link) => run(() => openSecurityLink(context, link)),
    completePasswordReset: (handle, newPassword) => run(() => completePasswordReset(context, handle, newPassword)),
    completeEmailVerification: (handle) => run(() => completeEmailVerification(context, handle)),
    readDevice: (userCode) => run(() => readDevice(context, userCode)),
    approveDevice: (userCode, credentials) => run(() => approveDevice(context, userCode, credentials)),
    denyDevice: (userCode) => run(() => denyDevice(context, userCode)),
    createAppCode: (request) => run(() => createAppCode(context, request)),
    signInWithPage: (pageOptions) => run(() => signInWithPage(context, pageOptions)),
    handleRedirect: (url) => run(() => handleRedirect(context, url)),
    getToken: (tokenOptions) => run(() => getToken(context, tokenOptions)),
    fetch: (input, init) => run(() => authFetch(context, input, init)),
    signOut: () => run(() => signOut(context)),
    dispose() {
      disposed = true;
      stopListening?.();
      autoRefresh?.stop();
    }
  };
}

export default { create, TokenError, tokenDtoStore, version };
