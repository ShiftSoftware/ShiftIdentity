import type { Context } from './context.ts';
import { field, getJson, isUnavailable, postJson, unavailable } from './http.ts';
import { continueWith } from './login.ts';
import { createVerifier, sha256Challenge } from './pkce.ts';
import { failureName, refused } from './protocol.ts';
import type { Provider, ProviderReturn, Providers, Refused, Unavailable } from './types.ts';

const V2 = '/api/identity/v2/';
const PROVIDERS: Record<Provider, string> = {
  microsoft: 'https://login.microsoftonline.com/',
  google: 'https://accounts.google.com/'
};

export async function getProviders(context: Context): Promise<Providers> {
  const response = await getJson(context, V2 + 'providers');
  const domains = field(response.body, 'microsoftDomains');
  return {
    microsoft: response.status === 200 && field(response.body, 'microsoft') === true,
    google: response.status === 200 && field(response.body, 'google') === true,
    microsoftDomains: response.status === 200 && Array.isArray(domains) ? domains.filter((domain) => typeof domain === 'string') : []
  };
}

export async function signInWithProvider(context: Context, provider: Provider, options?: { returnUrl?: string }): Promise<{ kind: 'redirecting' } | Refused | Unavailable> {
  if (!(provider in PROVIDERS)) throw new TypeError('LoginJS: provider must be "microsoft" or "google".');
  const verifier = createVerifier();
  const body: Record<string, string> = { codeChallenge: await sha256Challenge(verifier) };
  if (context.language) body.language = context.language;
  const response = await postJson(context, V2 + 'providers/' + provider + '/start', body);
  if (isUnavailable(response.status)) return unavailable(response);
  const url = field(response.body, 'url');
  if (response.status !== 200 || field(response.body, 'kind') !== 'providerRedirect' || typeof url !== 'string' || !url.startsWith(PROVIDERS[provider])) {
    return field(response.body, 'kind') === 'refused' ? refused(failureName(field(response.body, 'code')), response.body) : refused('invalidGrant', response.body);
  }
  context.storage.setItem(context.providerKey, JSON.stringify({ provider, verifier, returnUrl: options?.returnUrl ?? '' }));
  context.navigate(url);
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
  const result = await continueWith(context, 'providers/' + provider + '/complete',
    { handle: fragment.get(provider), codeVerifier: started.verifier }, started.verifier);
  return { ...result, provider, returnUrl };
}
