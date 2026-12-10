import { completeEmailVerification, completePasswordReset, openSecurityLink, requestEmailVerification, requestPasswordReset } from './account.ts';
import { createAppCode } from './app-code.ts';
import type { Context } from './context.ts';
import { approveDevice, denyDevice, readDevice } from './device.ts';
import { authFetch, TokenError } from './fetch.ts';
import { cancelStep, changePassword, completeMfa, confirmAuthenticator, confirmPassword, recoverAuthenticator, signIn } from './login.ts';
import { signOut } from './logout.ts';
import { getProviders, handleProviderReturn, signInWithProvider } from './providers.ts';
import { handleRedirect, signInWithPage } from './redirect.ts';
import { getToken } from './refresh.ts';
import { createSessionStore } from './session-store.ts';
import { tokenDtoStore } from './token-dto-store.ts';
import type { LoginClient, Options } from './types.ts';
import { createUserState } from './user.ts';

export type * from './types.ts';
export { TokenError, tokenDtoStore };

export const version = '0.3.0';

export function create(options: Options): LoginClient {
  const { identityUrl, appId, language, storageKey = 'loginjs.session' } = options ?? ({} as Options);
  if (typeof identityUrl !== 'string' || !identityUrl) throw new TypeError('LoginJS: create needs identityUrl.');
  if (appId !== undefined && typeof appId !== 'string') throw new TypeError('LoginJS: appId must be a string.');
  if (language !== undefined && typeof language !== 'string') throw new TypeError('LoginJS: language must be a string.');

  const storage = options.storage ?? globalThis.localStorage;
  if (!storage) throw new TypeError('LoginJS: no localStorage here; pass a storage object.');
  const store = options.sessionStore ?? createSessionStore(storage, storageKey);
  const user = createUserState(store.read());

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
    navigate: options.navigate ?? ((url) => globalThis.location.assign(url)),
    timeoutMs: 30000,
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

  store.onOtherTabChange?.(() => user.update(store.read()));

  return {
    getUser: () => user.get(),
    onUserChange: (listener) => user.subscribe(listener),
    signIn: (credentials) => signIn(context, credentials),
    completeMfa: (code) => completeMfa(context, code),
    confirmPassword: (password) => confirmPassword(context, password),
    changePassword: (newPassword) => changePassword(context, newPassword),
    confirmAuthenticator: (code) => confirmAuthenticator(context, code),
    recoverAuthenticator: (details) => recoverAuthenticator(context, details),
    cancelStep: () => cancelStep(context),
    getProviders: () => getProviders(context),
    signInWithProvider: (provider, providerOptions) => signInWithProvider(context, provider, providerOptions),
    handleProviderReturn: (url) => handleProviderReturn(context, url),
    requestPasswordReset: (identifier) => requestPasswordReset(context, identifier),
    requestEmailVerification: (identifier) => requestEmailVerification(context, identifier),
    openSecurityLink: (link) => openSecurityLink(context, link),
    completePasswordReset: (handle, newPassword) => completePasswordReset(context, handle, newPassword),
    completeEmailVerification: (handle) => completeEmailVerification(context, handle),
    readDevice: (userCode) => readDevice(context, userCode),
    approveDevice: (userCode, credentials) => approveDevice(context, userCode, credentials),
    denyDevice: (userCode) => denyDevice(context, userCode),
    createAppCode: (request) => createAppCode(context, request),
    signInWithPage: (pageOptions) => signInWithPage(context, pageOptions),
    handleRedirect: (url) => handleRedirect(context, url),
    getToken: (tokenOptions) => getToken(context, tokenOptions),
    fetch: (input, init) => authFetch(context, input, init),
    signOut: () => signOut(context)
  };
}

export default { create, TokenError, tokenDtoStore, version };
