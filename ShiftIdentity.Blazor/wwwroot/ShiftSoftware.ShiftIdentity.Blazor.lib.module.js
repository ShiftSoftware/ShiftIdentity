// Opens the sign-in page before the app downloads, when nobody is signed in in this browser.
//
// Blazor finds this file by its name and calls beforeWebAssemblyStart before it downloads the app. No page has to load it.
// An app turns it on in its settings: "ShiftIdentity": { "SignInFirst": true }, in the file that has the addresses of
// Identity. The app must have no page that people open without signing in: this file knows the address, not what the page
// allows. With this setting, a sign-out opens the sign-in page too, and not the start page (DefaultApp in ShiftBlazor).
//
// It only saves a download. It protects nothing: the app and the API check the session as they do without it. So whatever
// is missing or fails here, the app starts, and signs in by itself.

// The pages of Identity that work without a session, as in ShiftSoftware.ShiftIdentity.Dashboard.Blazor.lib.module.js.
export const pages = ['login', 'auth/authcode', 'device', 'resetpassword', 'verifyemail', 'sendresetpasswordlink', 'sendemailverificationlink'];

export async function beforeWebAssemblyStart() {
  // The browser is leaving for the sign-in page, so the app must not start.
  if (await signInFirst()) await new Promise(() => {});
}

export async function signInFirst() {
  try {
    // Only the app can tell whether what is saved is still a session. It starts at once then, without a request here. And
    // so nobody is sent away whom the app itself would let stay.
    if (/(?:^|;\s*)refresh-token=[^;\s]/.test(document.cookie) || localStorage.getItem('token')) return false;

    const base = new URL(document.baseURI).pathname;
    if (!location.pathname.startsWith(base)) return false;
    const path = location.pathname.slice(base.length);
    if (worksWithoutSession(path.toLowerCase().replace(/\/+$/, ''))) return false;

    const setting = await readSettings();
    if (setting('ShiftIdentity', 'SignInFirst') !== true) return false;

    const appId = setting('ShiftIdentity', 'AppName');
    const identityUrl = setting('ShiftIdentity', 'BaseUrl');
    // Identity's own app has no AppName, and its address is in FrontEndBaseUrl.
    const pageUrl = appId ? setting('ShiftIdentity', 'FrontEndBaseUrl') : setting('FrontEndBaseUrl');
    if (!pageUrl) return false;

    const returnUrl = path + location.search + location.hash;
    // This app hosts Identity. The whole address counts: another app can be under a path of the same host.
    if (new URL(pageUrl.replace(/\/*$/, '/')).href === document.baseURI) {
      const page = new URL('Identity/login', document.baseURI);
      if (returnUrl) page.searchParams.set('ReturnUrl', returnUrl);
      leaveFor(page.href);
      return true;
    }
    if (!appId || !identityUrl) return false;

    const { create } = await import('./login-js/dist/index.js');
    const client = create({
      identityUrl: identityUrl.replace(/\/(api\/?)?$/i, ''),
      pageUrl,
      appId,
      cookieDomain: setting('CookieDomain') || undefined,
      navigate: leaveFor
    });
    try {
      await client.signInWithPage({ returnUrl: '/' + returnUrl });
    } finally {
      // If the page did not open, the app starts and has a client of its own.
      client.dispose();
    }
    return true;
  } catch {
    return false;
  }
}

// auth/token is where the app receives the answer of the sign-in page.
const worksWithoutSession = (path) =>
  path === 'auth/token' || pages.some((page) => path === 'identity/' + page || path.startsWith('identity/' + page + '/'));

// In place of this page in the history: Back leads to where the person came from, not to an app that sends them here again.
const leaveFor = (url) => location.replace(url);

// Reads what the app reads: appsettings.json, and over it the file of the environment. The first alone may hold the values
// of another environment, and with them the address of another Identity.
async function readSettings() {
  const environment = globalThis.Blazor._internal.getApplicationEnvironment();
  if (!environment) throw new Error('The environment of the app is not known.');
  const files = await Promise.all([`appsettings.${environment}.json`, 'appsettings.json'].map(async (name) => {
    const response = await fetch(new URL(name, document.baseURI), { cache: 'no-cache' });
    if (response.status === 404) return null;
    if (!response.ok) throw new Error(`${name} could not be read.`);
    // A host can answer with index.html and 200 for a file that it does not have, as Azure Static Web Apps does.
    if (response.headers.get('content-type')?.toLowerCase().startsWith('text/html')) return null;
    return response.json();
  }));
  return (...names) => files.map((file) => names.reduce(child, file)).find((value) => value !== undefined);
}

// The app reads its settings without regard to upper and lower case.
function child(settings, name) {
  const key = Object.keys(settings ?? {}).find((key) => key.toLowerCase() === name.toLowerCase());
  return key === undefined ? undefined : settings[key];
}
