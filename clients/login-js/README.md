# Login JS

Sign-in for ShiftIdentity from any JavaScript app: read the signed-in user, sign in (headless or through Identity's
login page), sign out, listen for user changes, and get a fresh access token. It ships on npm as
`@shift-software/login-js` (0.2.0 and earlier as `shift-login-js`), and jsDelivr serves it from there. The API is
documented in `docs/index.html`; open it in a browser.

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

It reads the host's `identity-auth.json` (title, logo, colour, fonts, languages) and takes the Identity API from the
host's `appsettings.*.json` whose `FrontEndBaseUrl` is the page's origin. Arabic, Kurdish and Russian texts are in
`src/auth-pages/i18n/`, which `../LoginJsGenerator` builds from ShiftFrameworkLocalization each time it is built.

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
| `src/token-dto-store.ts` | `tokenDtoStore`: keeps the session where ShiftIdentity's Blazor apps read it. |
| `src/redirect.ts` | `signInWithPage` and `handleRedirect` (Identity's AuthCode page and the code exchange). |
| `src/refresh.ts` | `getToken`: one refresh at a time, back-off, sign-out on refusal. |
| `src/logout.ts` | `signOut`. |
| `src/user.ts` | The user from the session, and `onUserChange`. |
| `src/session-store.ts` | The session in `localStorage`, and changes from other tabs. |
| `src/pkce.ts` | Verifiers and challenges. |
| `src/protocol.ts` | ShiftIdentity's enums and its token shape. |
| `src/http.ts` | `fetch` with a timeout; failures become status 0. |
| `src/types.ts`, `src/context.ts` | The public types, and the state a client's parts share. |
| `src/auth-pages/` | `mountAuthPages`: the flows (`index.ts`), screens, notices and fields (`ui.ts`), config, languages and fonts (`settings.ts`), and the translations. |

## Tests

| Command | Runs against |
|---|---|
| `npm test` | Type check, then unit tests with a fake server. Node 22.18 or later runs the `.ts` sources directly. |
| `npm run test:identity` | A running ShiftIdentity host (default `http://localhost:5105`, user `SuperUser` / `1`). |
| `npm run test:browser` | The same host from real Edge, through the playground on `http://localhost:5300`. Builds first. |

`test:identity` and `test:browser` read `LOGINJS_IDENTITY_URL`, `LOGINJS_USERNAME`, `LOGINJS_PASSWORD` and
`LOGINJS_APP_ID` (default `loginjs-dev`). The forced-password-change and lockout cases also need
`LOGINJS_SQL_DATABASE`, the host's local SQL Express database, because they set and reset flags on the user there.
They are skipped without it. Run them only against a local test database.

### Against TIQ Identity

TIQ Identity's Development settings register the app `loginjs-dev` with the address `http://localhost:5300`.

1. Bring the local `Identity` database up to date:
   `dotnet ef database update --context DB --project ToyotaIdentity.Data --startup-project ToyotaIdentity.API`
2. Run the API: `dotnet run --launch-profile http` in `ToyotaIdentity.API`.
3. Here: `npm install`, then `LOGINJS_SQL_DATABASE=Identity npm run test:identity` and `npm run test:browser`.

The MFA, lockout and forced-password-change cases change SuperUser in that database and put it back afterwards.

`npm run dev` serves the playground on `http://localhost:5300` to try each call by hand.

## Release

`azure-pipelines.yml` publishes to npm when a tag `login-js-release-<version>` is pushed, and never on pull requests.

1. Raise `version` in `package.json` (and `version` in `src/index.ts`), merge to `master`.
2. Tag that commit `login-js-release-<version>` (for example `login-js-release-0.2.0`) and push the tag.
3. The pipeline checks the tag matches the version, runs `npm test`, builds, and publishes with the `NPM` service
   connection. npm stages the publish: nothing is released yet.
4. On npmjs.com, a maintainer of `@shift-software/login-js` approves the staged release. Only then is the version installable.
5. Run `npm run purge` so jsDelivr drops its cached `@latest` files. The pipeline also purges, but that runs before
   the approval.

jsDelivr needs no setup: every npm version is at `https://cdn.jsdelivr.net/npm/@shift-software/login-js@<version>/`.

## Limits of the current server

- Sessions from the page flow renew through the legacy `api/Auth/Refresh`, because `v2/refresh` refuses them.
- There is no sign-out route, so `signOut()` clears this device only.
- Microsoft and Google sign-in work through the page flow only.

## Security

Everything in the browser can be read and edited by its user, including `localStorage`. Login JS uses a stored
session only when it has the exact shape it wrote; anything else reads as signed out, and user details in the wrong
shape read as empty values. A hand-edited but well-formed value (another name, a later expiry) changes only what this
page shows: the server checks the token's signature on every request and refuses a forged one. Use the user and its
access trees to show and hide UI, never as a security decision.

## License

Copyright 2026 Shift Software Company for General Trading and Information Technology Ltd. Licensed under the [Apache License, Version 2.0](LICENSE).
