import { completeEmailVerification, completePasswordReset, openSecurityLink, requestEmailVerification, requestPasswordReset } from './account.ts';
import { createAppCode } from './app-code.ts';
import { createAsyncSessionStore } from './async-session-store.ts';
import { startAutoRefresh } from './auto-refresh.ts';
import type { Context } from './context.ts';
import { approveDevice, denyDevice, readDevice } from './device.ts';
import { authFetch, TokenError } from './fetch.ts';
import { openPage, openSignInWindow, pageVisibility, webCrypto } from './lib/browser.ts';
import { cancelStep, changePassword, completeMfa, confirmAuthenticator, confirmPassword, recoverAuthenticator, signIn } from './login.ts';
import { signOut } from './logout.ts';
import { getProviders, handleProviderReturn, signInWithProvider } from './providers.ts';
import { handleRedirect, signInWithPage } from './redirect.ts';
import { getToken } from './refresh.ts';
import { createSessionState } from './session-state.ts';
import { createSessionStore } from './session-store.ts';
import { tokenDtoStore } from './token-dto-store.ts';
import type { AsyncKeyValueStorage, BlazorRef, KeyValueStorage, LoginClient, Options, SessionChange, SessionStore, User } from './types.ts';
import { createUserState } from './user.ts';
import { signInWithWindow } from './window.ts';

export type * from './types.ts';
export { TokenError, tokenDtoStore };

export const version = '0.8.1';

function sharedStore(storage: KeyValueStorage, options: Options, earlierKey: string): SessionStore {
  const store = tokenDtoStore({ storage, cookieDomain: options.cookieDomain, now: options.now });
  // The key up to 0.3.0.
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
  const saved = storage.getItem(storageKey);
  const asyncSaved = saved && typeof saved !== 'string' ? saved : null;
  const asyncStore = asyncSaved && !options.sessionStore ? createAsyncSessionStore(storage as AsyncKeyValueStorage, storageKey, asyncSaved) : null;
  if (!asyncStore) asyncSaved?.catch(() => {});
  const store: SessionStore = options.sessionStore ?? asyncStore ?? (options.storageKey === undefined
    ? sharedStore(storage as KeyValueStorage, options, storageKey)
    : createSessionStore(storage as KeyValueStorage, storageKey));
  const now = options.now ?? Date.now;
  const user = createUserState(store.read());
  const sessionState = createSessionState({ now, key: storageKey + '.ended', cookieDomain: store.cookieDomain, storage: asyncSaved ? null : storage as KeyValueStorage });
  sessionState.start(store.read());
  let autoRefresh: ReturnType<typeof startAutoRefresh> | null = null;
  let disposed = false;

  const context: Context = {
    identityUrl: identityUrl.replace(/\/+$/, ''),
    pageUrl: (options.pageUrl ?? identityUrl).replace(/\/+$/, ''),
    appId,
    language,
    storage,
    redirectKey: storageKey + '.redirect',
    signedOutKey: storageKey + '.signedOut',
    cookieDomain,
    providerKey: storageKey + '.provider',
    store,
    user,
    session: sessionState,
    fetch: options.fetch ?? globalThis.fetch.bind(globalThis),
    now,
    navigate: options.navigate ?? openPage,
    openWindow: options.openWindow ?? openSignInWindow,
    windowAttempt: null,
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
    signOuts: 0,
    attempt: 0,
    startSession(session) {
      if (!store.read()) context.adopt(null);
      store.write(session);
      sessionState.forgetEnd();
      context.adopt(session);
    },
    endSession(reason) {
      context.generation += 1;
      context.refreshing = null;
      context.failures = 0;
      context.retryAt = 0;
      // Before the session goes, so that another tab that sees it gone also finds out why.
      // A page that has no session, such as Identity's before the sign-in, has nothing to say about another page's.
      if (reason !== undefined) sessionState.end(reason);
      else if (store.read() || !sessionState.signedOut()) sessionState.forgetEnd();
      store.clear();
      context.adopt(null);
    },
    adopt(session) {
      // Before the user: whoever hears that there is no user can then already know why.
      sessionState.update(session);
      user.update(session);
      autoRefresh?.sessionChanged();
    }
  };

  const start = () => {
    if (disposed) return;
    if (asyncStore) sessionState.start(store.read());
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
    onSessionChange: (listener: ((change: SessionChange) => void) | BlazorRef, method?: string) =>
      sessionState.subscribe(typeof listener === 'object' && method
        ? (value) => { listener.invokeMethodAsync(method, value).catch(() => {}); }
        : listener as (change: SessionChange) => void),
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
    requestPasswordReset: (identifier, emailOptions) => run(() => requestPasswordReset(context, identifier, emailOptions)),
    requestEmailVerification: (identifier, emailOptions) => run(() => requestEmailVerification(context, identifier, emailOptions)),
    openSecurityLink: (link) => run(() => openSecurityLink(context, link)),
    completePasswordReset: (handle, newPassword) => run(() => completePasswordReset(context, handle, newPassword)),
    completeEmailVerification: (handle) => run(() => completeEmailVerification(context, handle)),
    readDevice: (userCode) => run(() => readDevice(context, userCode)),
    approveDevice: (userCode, credentials) => run(() => approveDevice(context, userCode, credentials)),
    denyDevice: (userCode) => run(() => denyDevice(context, userCode)),
    createAppCode: (request) => run(() => createAppCode(context, request)),
    signInWithPage: (pageOptions) => run(() => signInWithPage(context, pageOptions)),
    signInWithWindow: (windowOptions) => signInWithWindow(context, windowOptions),
    handleRedirect: (url) => run(() => handleRedirect(context, url)),
    getToken: (tokenOptions) => run(() => getToken(context, tokenOptions)),
    fetch: (input, init) => run(() => authFetch(context, input, init)),
    signOut: () => run(() => signOut(context)),
    dispose() {
      disposed = true;
      context.windowAttempt?.cancel();
      stopListening?.();
      autoRefresh?.stop();
    }
  };
}

export default { create, TokenError, tokenDtoStore, version };
