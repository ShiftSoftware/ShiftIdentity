import test from 'node:test';
import assert from 'node:assert/strict';
import { chooseLanguage, findSite, languages } from '../../src/auth-pages/settings.ts';
import { state } from '../../src/auth-pages/state.ts';

const SETTINGS = {
  '/appsettings.json': { ShiftIdentityAuthority: false },
  '/appsettings.Production.json': { BaseURL: 'https://api.example.com/api/', FrontEndBaseUrl: 'https://identity.example.com', CookieDomain: 'example.com', HelpGuideUrl: 'https://example.com/guide.pdf' },
  '/appsettings.Staging.json': { BaseURL: 'https://api-staging.example.com/api/', FrontEndBaseUrl: 'https://staging.example.net', CookieDomain: 'example.net' }
};

function page(origin, files = SETTINGS) {
  globalThis.location = new URL(origin);
  globalThis.fetch = async (url) => files[url]
    ? new Response(JSON.stringify(files[url]))
    : new Response('<!DOCTYPE html>', { status: 200, headers: { 'Content-Type': 'text/html' } });
}

test('the API and help guide come from the settings file for this origin', async () => {
  page('https://staging.example.net');
  assert.deepEqual(await findSite({}), { api: 'https://api-staging.example.com/api/', cookieDomain: undefined, helpGuideUrl: undefined });
  page('https://identity.example.com');
  assert.deepEqual(await findSite({}), { api: 'https://api.example.com/api/', cookieDomain: undefined, helpGuideUrl: 'https://example.com/guide.pdf' });
});

test('the cookie domain is used only when the page config asks for it', async () => {
  page('https://identity.example.com');
  assert.equal((await findSite({ cookieDomain: true })).cookieDomain, 'example.com');
  assert.equal((await findSite({ cookieDomain: 'shared.example.com' })).cookieDomain, 'shared.example.com');
});

test('without a matching settings file the API is the page origin, unless the config names one', async () => {
  page('https://elsewhere.example.org');
  assert.equal((await findSite({})).api, 'https://elsewhere.example.org');
  assert.equal((await findSite({ api: 'https://other.example.org/api/' })).api, 'https://other.example.org/api/');
});

test('languages default to English, guess right to left, and honour ?lang', () => {
  globalThis.localStorage = { getItem: () => null };
  state.config = {};
  assert.deepEqual(languages().map((item) => item.culture), ['en-US']);
  state.config = { languages: [{ culture: 'en-US' }, { culture: 'ar-IQ', label: 'العربية' }, { culture: 'ku-IQ', rtl: false }] };
  assert.deepEqual(languages().map((item) => [item.culture, item.rtl]), [['en-US', false], ['ar-IQ', true], ['ku-IQ', false]]);
  state.query = new URLSearchParams('lang=AR-iq');
  assert.equal(chooseLanguage().culture, 'ar-IQ');
  state.query = new URLSearchParams();
  assert.equal(chooseLanguage().culture, 'en-US');
});
