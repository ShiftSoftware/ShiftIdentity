# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Stack

Static HTML, CSS and ES modules, no framework and no build step for the site itself. It imports the library from
`/dist`, which `npm run build` writes. `npm run dev` serves it locally; `site/export.mjs` writes a folder for any static
host. Decided by the owner, 2026-12-20.

## Users

Public developers who find `@shift-software/login-js` on npm or GitHub: front-end and full-stack developers adding
sign-in for a ShiftIdentity server to a plain JS, React, Vue, Blazor or React Native (Expo) app. They come to decide
whether it fits, to try it without setting anything up, and then to look things up while integrating.

## Product Purpose

Shift Login JS is sign-in for ShiftIdentity from any JavaScript app: read the signed-in user, sign in with your own form
or through Identity's page, take every step a sign-in can ask for (MFA, password change, authenticator setup,
recovery, email verification), keep the session renewed, call APIs with a fresh token, and sign out. Its auth pages
draw the whole sign-in UI on plain HTML or inside an app's element, brandable with a logo and a colour.

## Positioning

The client half of ShiftIdentity, generated from the server's own C# wire types, so it cannot drift from the server.
One core with no UI and no browser requirement, plus ready auth pages on top of it. No runtime dependencies.

## Operating Context

Installed from npm or imported from jsDelivr (a fixed version). Shares the session with ShiftIdentity's Blazor apps (the
`token` local storage entry and an optional shared cookie domain). Renewal runs only while the page is visible; tabs
take turns with a Web Lock.

## Capabilities and Constraints

- Core: `create`, `getUser`, `onUserChange`, `signIn`, `completeMfa`, the step calls, `signInWithPage`,
  `handleRedirect`, `getToken`, `fetch`, `signOut`, `dispose`, password reset, email verification, device sign-in.
- Auth pages: sign-in with every step, app consent, device sign-in, password reset, email verification; English,
  Arabic, Kurdish, Russian, with right-to-left.
- Microsoft and Google go through Identity's page only. Server sign-out needs a server that rotates refresh tokens.
- Version and licence: see `package.json` (Apache-2.0).

## Brand Commitments

- Name: **Shift Login JS** (owner, 2026-12-20). The npm package stays `@shift-software/login-js`.
- Shift Software's logo (`images/shift.png`: black "SH/FT" on yellow, the I drawn as a slash) and its yellow
  `#f8cb4e`, which the auth pages already use as their default colour.

## Evidence on Hand

- The real library, its auth pages and the playgrounds' fake Identity built from `test/fixtures/wire.json`.
- The demo video in `site/media/`, recorded from the real pages.
- No customers, download counts, benchmarks or testimonials exist; none may be invented.

## Product Principles

1. Show the real thing running, never a picture of it.
2. Every claim matches the docs and the code.
3. Trying it needs no server and no account.
4. The docs stay the reference; the showcase points into them.
