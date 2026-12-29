# Login JS

Sign-in for ShiftIdentity from any JavaScript app: read the signed-in user, sign in (headless or through Identity's
login page), sign out, listen for user changes, get a fresh access token, and call APIs with it (`auth.fetch`). It comes
in two parts: the core, which has no UI and needs no browser, and the auth pages, built on the core. It ships on npm as
`@shift-software/login-js` (0.2.0 and earlier as `shift-login-js`), and jsDelivr serves it from there. Its site, Shift
Login JS, is in `site/`: the showcase, the docs and the playgrounds (see [The site](#the-site)).

TypeScript, built to ES modules with type declarations (`npm run build` writes `dist/`). No runtime dependencies.

```sh
npm install @shift-software/login-js
```

```js
import LoginJS from '@shift-software/login-js';

const auth = LoginJS.create({ identityUrl: 'https://identity.example.com', appId: 'my-app' });
auth.onUserChange((user) => render(user));
await auth.signIn({ username, password });
```

Without a bundler, import it from jsDelivr. `@latest` always serves the newest release, so pages need no bump:

```html
<script type="module">
  import LoginJS from 'https://cdn.jsdelivr.net/npm/@shift-software/login-js@latest/dist/index.js';
</script>
```

To try a local build in an app, run `npm run cdn` here. It serves this folder at the same paths as jsDelivr on
`http://localhost:7777` and rebuilds on every change, so the app only swaps the origin:

```html
<script type="module">
  import LoginJS from 'http://localhost:7777/npm/@shift-software/login-js@latest/dist/index.js';
</script>
```

## The session, and Blazor apps

Login JS keeps the session in the same place as ShiftIdentity's Blazor apps (the local storage entry `token`), so a user
who is signed in to a Blazor app stays signed in when a Login JS app takes its address, and the other way round. Apps on
sibling subdomains share the refresh token in a cookie; name the same domain as they do:

```js
const auth = LoginJS.create({ identityUrl, appId: 'my-app', cookieDomain: 'example.com' });
```

Set `cookieDomain` whenever the Blazor apps set theirs. Without it, on a server that rotates refresh tokens, the apps
replace each other's token and end the session. A session that 0.3.0 kept under `loginjs.session` is moved over.
`storageKey` keeps the session apart from the Blazor apps instead, and asynchronous storage always does.

At start, call `getToken()` before you decide that nobody is signed in: `getUser()` is `null` until a session that came
only from the cookie, or from before v2, has been renewed.

From Blazor's JavaScript interop, `onUserChange(dotNetObjectReference, 'MethodName')` calls a `[JSInvokable]` method, and so
does `onSessionChange`.

Login JS never replaces the page's `fetch`. `auth.fetch` is a function of its own.

### The sign-in page before a Blazor app downloads

A Blazor app is large, and only the running app sees that nobody is signed in. An app can look before it downloads:
without a saved session the browser goes to the sign-in page at once, and the app downloads after the sign-in. The app
turns it on in its settings, `wwwroot/appsettings.json` or the file of an environment beside it:

```json
{
  "CookieDomain": "example.com",
  "ShiftIdentity": {
    "SignInFirst": true,
    "AppName": "orders",
    "BaseUrl": "https://identity-api.example.com/api/",
    "FrontEndBaseUrl": "https://identity.example.com"
  }
}
```

Nothing else is needed: Blazor finds the script in the ShiftIdentity.Blazor package and runs it
(`ShiftSoftware.ShiftIdentity.Blazor.lib.module.js`). The values must be the ones the app passes to `AddShiftIdentity`,
and `CookieDomain` belongs there only when the app keeps the refresh token in a cookie. Identity's own app needs only
`SignInFirst`, beside the `FrontEndBaseUrl` it has already.

Do not turn it on in an app

- with a page that people open without signing in, or that works offline: the script knows the address, not what the page
  allows;
- that passes `noNeedAuthCode` to `AddShiftIdentity`: the script opens the page with the consent step;
- that has the same address as Identity but signs in as an app beside it: the script takes it for Identity's own app.

It is not a protection: the app and the API check the session as before. When a value is missing or something fails, the
app starts and signs in by itself. A saved session, also one that has ended, starts the app at once. Without one, every
app with this package reads its two settings files before it downloads, also when `SignInFirst` is not set.

## Renewal

The access token is renewed when `getToken` finds it expired or about to, a minute before it expires
(`refresh: { beforeExpiry: false }` turns that off), and, when you ask for it, on an interval
(`refresh: { everySeconds: 50 }`). The timers run only while the page is visible: Identity counts each renewal as the
user being active. Tabs of one app take turns with a Web Lock; apps on other subdomains that share the refresh cookie
are handled by reading the cookie again right before and after each refresh. A refresh whose answer is lost is sent again
at once, inside the ten seconds in which a server that rotates refresh tokens repeats its answer.

A session ends only when Identity refuses it at both `v2/refresh` and the older `api/Auth/Refresh`. Servers from before
2026.12.8.1 renew an app's session only at the older address, and so does every server for a session from before v2.

`signOut` clears the session here and then ends it on the server, best effort, with a three second limit.

`onSessionChange` tells an ended session from a sign-out, which `onUserChange` cannot: both leave no user. It runs first, in
every tab, so an app can keep a page with typed data open and ask for a new sign-in. The tab or app whose renewal was
refused leaves the time in `loginjs.session.ended`, or in the cookie `identity-session-ended` with a `cookieDomain`, and the
others read it when they find the session gone. A page that starts with a session that is already over is signed out: nobody
has typed anything in it yet.

`signInWithWindow` signs in through Identity's page in a small window. The window comes back to the app's callback page, where
`handleRedirect` passes the code on with a `BroadcastChannel` and closes the window. The page that opened it exchanges the
code, because only it has the verifier, so two tabs can sign in at the same time. The window is not watched: after a page that
cuts the link between two windows, an open one looks closed.

Identity's page keeps a session of its own. After `signOut`, `signInWithPage` adds `SignOut=true` to the page's address until
a sign-in through the page is done. The page then ends its own session and shows the sign-in form, so the next person cannot
continue as the previous user. Until an app opens the page, Identity's session goes on: an app with a start page that needs
no sign-in calls `signInWithPage` right after `signOut`. A page from before this ignores the value and shows Allow. Apps with
a session of their own stay signed in; apps that share the refresh cookie share the sign-out.

## Without a browser

The core uses no DOM, `location` or `localStorage` when you pass `storage` (its functions may return promises),
`crypto`, `visibility` and, for Identity's page, `navigate`. `examples/expo` is an Expo app with its own sign-in UI;
its README says how to run it. With asynchronous storage, wait for `auth.ready` before the first `getUser()`.

## Global auth

`@shift-software/login-js/global` needs no code to set up. Add the script, and the page has one global, `shiftAuth`,
with every function of the client:

```html
<script type="module" src="https://cdn.jsdelivr.net/npm/@shift-software/login-js@latest/dist/global.js"
        data-identity-url="https://identity.example.com" data-app-id="orders"></script>
```

```js
const user = shiftAuth.getUser();
const token = await shiftAuth.getToken();
await shiftAuth.signInWithPage({ returnUrl: '/orders' });
await shiftAuth.signOut();
```

- The client behind `shiftAuth` is created by itself at the first use of a function.
- The session renews by itself: before it runs out and every 50 seconds while the tab is visible. `data-refresh-seconds`
  changes the interval, and `data-refresh="off"` stops it.
- The options come from the script tag: `data-identity-url` (the page's own origin when left out), `data-page-url`,
  `data-app-id`, `data-cookie-domain` and `data-language`. A page that only knows them at run time sets
  `window.shiftAuthOptions` before the script, or calls `shiftAuth.configure({ ... })` before the first use; both take
  the same options as `create` and win over the script tag.

## Auth pages

`@shift-software/login-js/auth-pages` runs ShiftIdentity's auth pages (sign-in with every step it can ask for, app consent,
device sign-in, password reset and email verification) on plain HTML. ShiftIdentity ships the default page; a host can
restyle it with CSS or use its own markup. The script finds the page's parts by `data-screen`, `data-form`,
`data-part` and `data-action`, switches screens by class, and leaves all motion to the CSS.

```html
<script type="module">
  import { mountAuthPages } from 'https://cdn.jsdelivr.net/npm/@shift-software/login-js@latest/dist/auth-pages/index.js';
  mountAuthPages();
</script>
```

It reads the host's `identity-auth.json` (the branding below, fonts and languages) and takes the Identity API from the
host's `appsettings.*.json` whose `FrontEndBaseUrl` is the page's origin.

ShiftIdentity.Dashboard.Blazor ships this page as a file at each of Identity's sign-in addresses (`Identity/login`,
`Identity/Auth/AuthCode`, `Identity/device`, `Identity/ResetPassword`, `Identity/VerifyEmail`,
`Identity/SendResetPasswordLink` and `Identity/SendEmailVerificationLink`), each as `<address>/index.html` in the host's
published files. A static host returns the file, and `app.MapShiftIdentityDashboard()` returns it on an ASP.NET Core
host, so a host configures nothing. Where the host returns the app instead, as for `Identity/ResetPassword/{id}`, the
package's Blazor startup script opens the page before the app loads.

Without any configuration the default pages carry Shift Software's logo, name and yellow, and offer only the username
and password. A host brands them, in that file or in an app's `config`, with its own logo and colour:

```json
{
  "logo": "/img/logo.svg",
  "primaryColor": "#0f766e",
  "providers": { "microsoft": true }
}
```

- `logo` and `primaryColor` replace Shift's. Text on the colour turns dark by itself when the colour is light.
- `organization` is the name beside the logo; without it, `title` is shown there. With a `logo` of your own and neither
  of them, no name is shown.
- `providers` turns on the Microsoft and Google buttons. Each is off until it is `true` here, and shows only when the
  Identity server offers it too.
- `icon` is the browser tab's icon, `title` the tab's title, and `footnote` a line under the card.
- `cookieDomain` is `true` on an Identity host whose own Blazor app keeps the refresh token in a cookie
  (`RefreshTokenStorage.Cookie`). The page then takes the domain from `CookieDomain` in the host's `appsettings.*.json`
  and saves the session the same way. Without it that app does not see the sign-in.

An app (React, Blazor or any other) mounts the same pages into an element of its own by passing its client:

```js
const unmount = await mountAuthPages({
  root: document.getElementById('sign-in'),
  client: auth,
  config: { organization: 'My company', logo: '/logo.svg', icon: '/favicon.svg' },
  returnUrl: '/orders',
  onSignedIn: (returnUrl) => { unmount(); router.navigate(returnUrl); }
});
```

When `root` has no page parts, the default markup and its styles are drawn inside it, scoped to `.login-js-auth`. In an
app the pages keep the language, title and history of the document as they are, and `unmount()` puts the app's tab icon
back if `icon` replaced it; `screen` opens `login` (the default),
`device`, `requestReset` or `requestVerification`, and `config` is an object or the address of a JSON file. Without
`onSignedIn` a sign-in goes to `returnUrl`. `unmount()` removes what was drawn and every listener. Microsoft and Google
go through Identity's login page, which returns to the app's `RedirectUri/Auth/Token` with a code; mount the pages there
too and they finish the sign-in, or call `handleRedirect` there yourself.

**Every screen has a way back.** On Identity's own page each screen is an entry of the browser's history. The browser's
Back does the same as the arrow in the card, Forward and a reload open a help screen again, and a step of a sign-in, which
cannot open again, gives the login form. In an app only the arrow goes back. Going back from a step cancels it on the
server and empties the passwords and codes. `places.ts` holds these rules.

**Every screen fits its window.** `test/browser/pages-behaviour.test.js` opens every state of the playground at six sizes,
in a left-to-right and a right-to-left language, and fails when a screen scrolls or a text breaks onto a second line
without need. Give every new screen or message a state in `site/playground/states.js`, so that this test sees it.

A markup of your own needs the parts `card` and `viewport`, and every screen that your people can reach. It can leave out
any other part. The parts for the ways out are `back`, `exit` (from the pages of an email link
to the login page), `help` (the link under the form, hidden while an error shows) and `noticeHelp` (the same link inside
the error).

Arabic, Kurdish and Russian texts are in
`src/auth-pages/i18n/`, kept in step with the Identity resources in ShiftFrameworkLocalization.

## Generated from the server

Nothing about the server's wire format is written by hand. Building `../LoginJsGenerator` writes:

- `src/generated/identity.ts`: every type marked `[TypeScriptModel]` and the types they use, the enums with their
  numbers, the `AuthOutcome` union by its `kind`, and the routes (`IdentityV2Routes`, `IdentityAuthRoutes`), the
  constants in ShiftIdentity.AspNetCore's `Endpoints/IdentityRoutes.cs` that the endpoints map.
- `test/fixtures/wire.json`: one answer of every kind the server sends, serialized from the C# types in camelCase and in
  PascalCase, with the status code `AdmissionEndpoints.Result` gives it. `test/unit/wire.test.js` runs each through
  Login JS.

Both files are committed. When a build changes them, it runs `npm test` here and fails when Login JS no longer fits
them, so a change to a wire type or route needs any fix to Login JS in the same change. When Login JS starts sending a
new request type, mark it `[TypeScriptModel]`. A new route goes in `IdentityRoutes.cs`.

## Source

One file per job:

| File | Does |
|---|---|
| `src/index.ts` | `create()`: builds a client and wires the parts below. |
| `src/login.ts` | `signIn`, `completeMfa` and the steps a sign-in can ask for: password change, authenticator setup and recovery (`v2/login`, `v2/login/mfa`, `v2/password-change/*`, `v2/mfa/*`). |
| `src/providers.ts` | `getProviders`, `signInWithProvider` and `handleProviderReturn` (Microsoft and Google). |
| `src/account.ts` | Password reset and email verification: the emails, and the pages their links open. |
| `src/device.ts` | `readDevice`, `approveDevice`, `denyDevice` (signing in a TV or kiosk with a code). |
| `src/app-code.ts` | `createAppCode`: the code Identity's sign-in page hands back to an app. |
| `src/fetch.ts` | `auth.fetch`: a request with a fresh access token, renewed and sent again once when the API answers `401`. |
| `src/token-dto-store.ts` | `tokenDtoStore`: keeps the session where ShiftIdentity's Blazor apps read it. |
| `src/signed-out.ts` | The marker that a sign-out leaves for the next `signInWithPage`. |
| `src/session-state.ts` | `onSessionChange`: signed in, ended or signed out, also between tabs and apps. |
| `src/window.ts` | `signInWithWindow`, and the return of its window. |
| `src/redirect.ts` | `signInWithPage` and `handleRedirect` (Identity's AuthCode page and the code exchange). |
| `src/refresh.ts` | `getToken`: one refresh at a time, also between tabs, the second try for a lost answer, back-off, sign-out on refusal. |
| `src/auto-refresh.ts` | The timers: before expiry and on an interval, only while visible. |
| `src/logout.ts` | `signOut`, here and on the server. |
| `src/user.ts` | The user from the session, and `onUserChange`. |
| `src/session-store.ts` | The session in `localStorage`, and changes from other tabs. |
| `src/async-session-store.ts` | The session in memory, loaded from and saved to asynchronous storage. |
| `src/protocol.ts` | Enum names from their numbers, refusals and the token shape. |
| `src/http.ts` | `fetch` with a timeout; failures become status 0. Answers are read in camelCase whatever casing the host sends. |
| `src/lib/` | General helpers: key casing by System.Text.Json's rule (`casing.ts`), PKCE verifiers and challenges (`pkce.ts`), a JWT's payload (`jwt.ts`), base64url (`base64url.ts`), reading a cookie (`cookie.ts`), the lock between tabs (`lock.ts`) and everything else that touches the browser (`browser.ts`). |
| `src/generated/` | The server's types, enums and routes (see above). |
| `src/types.ts`, `src/context.ts` | The public types, and the state a client's parts share. |
| `src/auth-pages/` | `mountAuthPages`: the flows (`index.ts`), the way between screens (`places.ts`), the texts that depend on the state (`texts.ts`), screens, notices and fields (`ui.ts`), config, languages and fonts (`settings.ts`), the default markup and styles (`markup.ts`, `styles.ts`), and the translations. |

## Tests

| Command | Runs against |
|---|---|
| `npm test` | `npm run test:unit`. |
| `npm run test:unit` | Type check, then unit tests with a fake server. Node 22.18 or later runs the `.ts` sources directly. |
| `npm run test:identity` | ShiftIdentity.DevHost from this repository, started on a throwaway database and stopped afterwards. |
| `npm run test:browser` | The same host from real Edge, through the playground, which passes Identity's paths on to the host, and every state of the auth pages playground. Builds first. |

The last two run `../../eng/Start-DevHost.ps1` (the .NET 11 SDK and SQL Server Express or Docker, as for the SQL tests) and sign
in as its seeded accounts: `dev-plain`, `dev-mfa` (its current code comes from `/dev/info`) and `dev-change`. The app is the
host's `test-client`, which returns to `https://client.invalid/callback`; the browser test sends that address back to
the playground. Set `LOGINJS_IDENTITY_URL` to run them against a DevHost that is already running.

The DevHost does not rotate refresh tokens, so rotation, its grace time and the logout address are tested against a fake
server (`test/unit/rotating-identity.js`).

The server's own rules (lockout, policies, concurrency) are tested in C# by ShiftIdentity.Tests.LongRunning; these
tests check only that Login JS talks to a real server correctly.

## The site

Everything about the site is in `site/`. `npm run dev` builds the library and serves it on `http://localhost:5300`:

| Address | Shows |
|---|---|
| `/` | The showcase. Its code on the left runs the real auth pages on the right; edit it and the pages change. |
| `/docs/` | The API documentation (`site/docs/index.html`). |
| `/playground` | Every call by hand, the auth pages with their settings, your own code against the client, and a log of each request. |
| `/pages` | Every screen and state of the auth pages. |
| `/auth-pages` | The auth pages mounted into an app's element. |

The showcase and the playground need no server: by default a ShiftIdentity runs in the page
(`site/assets/demo-identity.js`), answering with the server's own answers from `test/fixtures/wire.json`, chosen by
username (`jane`, `mfa`, `change`, `enroll`, `locked`, `offline`).

`npm run site` writes a static copy of the site to `site/out/` (or the folder given after `--`), with the library, fonts
and answers it reads, for any static host. The demo video is `site/media/login-js-demo.mp4`, recorded from the real
pages. `site/server.js` is also the server the browser tests run.

`/pages` shows the auth pages and needs no Identity server. The floating button opens a list of every page and state
(loading, errors, MFA, password change, device sign-in, expired links and so on), the language, the direction and the
branding; the arrows step through the states. Its answers come from `test/fixtures/wire.json`, and the pages go on from
any state by hand. The states are in `site/playground/states.js`.

`/playground` tries each call by hand. With `LOGINJS_IDENTITY_URL` set the server passes every path it does not serve
to that Identity, so open it with `?identity=http://localhost:5300` (and `&app=` for another app than `test-client`).

## Release

`azure-pipelines.yml` publishes to npm when a tag `login-js-release-<version>` is pushed, and never on pull requests.

1. Raise `version` in `package.json`, `src/index.ts` and `site/docs/index.html` (a unit test checks they match), merge to `master`.
2. Tag that commit `login-js-release-<version>` (for example `login-js-release-0.2.0`) and push the tag.
3. The pipeline checks the tag matches the version, runs `npm run test:unit`, builds, and publishes with the `NPM` service
   connection.
4. Wait until `npm view @shift-software/login-js version` shows the new version. This took up to 5 minutes until now. Nobody
   has to approve it. If it does not appear, look for it under Staged Packages on npmjs.com.
5. Run `npm run purge` so jsDelivr drops its cached `@latest` files. The pipeline also purges, but that can run before
   npm shows the version.

jsDelivr needs no setup: every npm version is at `https://cdn.jsdelivr.net/npm/@shift-software/login-js@<version>/`.

## Limits of the current server

- The page flow needs a ShiftIdentity host with the v2 app-code addresses (`v2/app-code` and `v2/app-code/token`).
  An older host answers `404`, and the page flow is refused.
- The server ends a session on sign-out only when it rotates refresh tokens (`RotateRefreshTokens`). Otherwise the
  logout address answers `404`, `signOut()` clears this device only, and the refresh token works until it expires.
- With rotation on, a refresh whose answer is lost and cannot be asked for again within ten seconds ends the session.
- Microsoft and Google sign-in work through the page flow only.

## Security

Everything in the browser can be read and edited by its user, including `localStorage`. Login JS uses a stored
session only when it has the exact shape it wrote; anything else reads as signed out, and user details in the wrong
shape read as empty values. A hand-edited but well-formed value (another name, a later expiry) changes only what this
page shows: the server checks the token's signature on every request and refuses a forged one. Use the user and its
access trees to show and hide UI, never as a security decision.

## License

Copyright 2026 Shift Software Company for General Trading and Information Technology Ltd. Licensed under the [Apache License, Version 2.0](LICENSE).
