# Login JS

Sign-in for ShiftIdentity from any JavaScript app: read the signed-in user, sign in (headless or through Identity's
login page), sign out, listen for user changes, and get a fresh access token. It ships on npm as `shift-login-js`, and
jsDelivr serves it from there. The API is documented in `docs/index.html`; open it in a browser.

TypeScript, built to ES modules with type declarations (`npm run build` writes `dist/`). No runtime dependencies.

```sh
npm install shift-login-js
```

```js
import LoginJS from 'shift-login-js';

const auth = LoginJS.create({ identityUrl: 'https://identity.example.com', appId: 'my-app' });
auth.onUserChange((user) => render(user));
await auth.signIn({ username, password });
```

Without a bundler, import it from jsDelivr, pinned to a version:

```html
<script type="module">
  import LoginJS from 'https://cdn.jsdelivr.net/npm/shift-login-js@0.1.0/dist/index.js';
</script>
```

## Source

One file per job:

| File | Does |
|---|---|
| `src/index.ts` | `create()`: builds a client and wires the parts below. |
| `src/login.ts` | `signIn` and `completeMfa` (headless, `v2/login` and `v2/login/mfa`). |
| `src/redirect.ts` | `signInWithPage` and `handleRedirect` (Identity's AuthCode page and the code exchange). |
| `src/refresh.ts` | `getToken`: one refresh at a time, back-off, sign-out on refusal. |
| `src/logout.ts` | `signOut`. |
| `src/user.ts` | The user from the session, and `onUserChange`. |
| `src/session-store.ts` | The session in `localStorage`, and changes from other tabs. |
| `src/pkce.ts` | Verifiers and challenges. |
| `src/protocol.ts` | ShiftIdentity's enums and its token shape. |
| `src/http.ts` | `fetch` with a timeout; failures become status 0. |
| `src/types.ts`, `src/context.ts` | The public types, and the state a client's parts share. |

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

`azure-pipelines.yml` publishes to npm when a tag `release-<version>` is pushed, and never on pull requests.

1. Raise `version` in `package.json` (and `version` in `src/index.ts`), merge to `main`.
2. Tag that commit `release-<version>` (for example `release-0.2.0`) and push the tag.
3. The pipeline checks the tag matches the version, runs `npm test`, builds, and publishes with the `NPM` service
   connection. npm stages the publish: nothing is released yet.
4. On npmjs.com, a maintainer of `shift-login-js` approves the staged release. Only then is the version installable.
5. Run `npm run purge` so jsDelivr drops its cached `@latest` files. The pipeline also purges, but that runs before
   the approval.

jsDelivr needs no setup: every npm version is at `https://cdn.jsdelivr.net/npm/shift-login-js@<version>/`.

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
