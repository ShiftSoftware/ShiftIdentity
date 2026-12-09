import type { Context } from './context.ts';
import type {
  AuthOutcome, CompleteProviderSignInRequest, SignInProviders, StartProviderSignInRequest
} from './generated/identity.ts';
import { IdentityV2Routes } from './generated/identity.ts';
import { getJson, isUnavailable, postJson, unavailable, v2 } from './http.ts';
import { continueWith } from './login.ts';
import { createVerifier, sha256Challenge } from './lib/pkce.ts';
import { failureName, refused } from './protocol.ts';
import type { Provider, ProviderReturn, Providers, Refused, Unavailable } from './types.ts';

const PROVIDERS: Record<Provider, string> = {
  microsoft: 'https://login.microsoftonline.com/',
  google: 'https://accounts.google.com/'
};

export async function getProviders(context: Context): Promise<Providers> {
  const response = await getJson(context, v2(IdentityV2Routes.providers));
  const body = response.status === 200 ? response.body as Partial<SignInProviders> | null : null;
  const domains = body?.microsoftDomains;
  return {
    microsoft: body?.microsoft === true,
    google: body?.google === true,
    microsoftDomains: Array.isArray(domains) ? domains.filter((domain) => typeof domain === 'string') : []
  };
}

export async function signInWithProvider(context: Context, provider: Provider, options?: { returnUrl?: string; callbackUrl?: string }): Promise<{ kind: 'redirecting' } | Refused | Unavailable> {
  if (!(provider in PROVIDERS)) throw new TypeError('LoginJS: provider must be "microsoft" or "google".');
  const verifier = createVerifier();
  const request: Partial<StartProviderSignInRequest> = { codeChallenge: await sha256Challenge(verifier) };
  if (context.language) request.language = context.language;
  // An app's sign-in comes back to the app's page; Identity's own pages (no appId) get it back on Identity's login page.
  if (context.appId) {
    const callbackUrl = options?.callbackUrl ?? globalThis.location?.href.split('#')[0];
    if (typeof callbackUrl !== 'string' || !callbackUrl) throw new TypeError('LoginJS: signInWithProvider needs callbackUrl outside a browser page.');
    request.appId = context.appId;
    request.callbackUrl = callbackUrl;
  }
  const response = await postJson(context, v2(IdentityV2Routes.providersStart, { provider }), request);
  if (isUnavailable(response.status)) return unavailable(response);
  const body = response.body as AuthOutcome | null;
  if (response.status !== 200 || body?.kind !== 'providerRedirect' || typeof body.url !== 'string' || !body.url.startsWith(PROVIDERS[provider])) {
    return body?.kind === 'refused' ? refused(failureName(body.code), body) : refused('invalidGrant', body);
  }
  context.storage.setItem(context.providerKey, JSON.stringify({ provider, verifier, returnUrl: options?.returnUrl ?? '' }));
  context.navigate(body.url);
  return { kind: 'redirecting' };
}

export async function handleProviderReturn(context: Context, url?: string): Promise<ProviderReturn | null> {
  const fragment = new URLSearchParams(new URL(url ?? globalThis.location.href).hash.slice(1));
  const provider = (Object.keys(PROVIDERS) as Provider[]).find((name) => fragment.has(name) || fragment.has(name + '-error'));
  if (!provider) return null;

  let started: { provider?: string; verifier?: string; returnUrl?: string } = {};
  try {
    started = JSON.parse(context.storage.getItem(context.providerKey) ?? '{}') ?? {};
  } catch {}
  context.storage.removeItem(context.providerKey);
  const returnUrl = typeof started.returnUrl === 'string' ? started.returnUrl : '';

  const error = fragment.get(provider + '-error');
  if (error !== null) return { ...refused(failureName(error), null), provider, returnUrl };
  if (started.provider !== provider || typeof started.verifier !== 'string') {
    return { kind: 'refused', reason: 'noPendingSignIn', provider, returnUrl };
  }
  const request: CompleteProviderSignInRequest = { handle: fragment.get(provider) ?? '', codeVerifier: started.verifier };
  const result = await continueWith(context, v2(IdentityV2Routes.providersComplete, { provider }), request, started.verifier);
  return { ...result, provider, returnUrl };
}
