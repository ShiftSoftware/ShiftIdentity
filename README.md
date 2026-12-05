# Login JS

Sign-in for ShiftIdentity from any JavaScript app: read the signed-in user, sign in (headless or through Identity's
login page), sign out, listen for user changes, and get a fresh access token. It will ship on npm
(`@shiftsoftware/login-js`) and as a `<script>` file from a CDN.

**Status: mock.** Every function returns fixed sample data and calls no server. The API is a proposal.

- `src/login.js`: the library, plain ES5 (works as a `<script>` that sets `window.LoginJS`, as CommonJS, or as AMD).
- `docs/index.html`: the API documentation. Open it in a browser.
- `npm test`: checks that the library has exactly the documented functions (Node 18 or later).

## License

Copyright 2026 Shift Software Company for General Trading and Information Technology Ltd. Licensed under the [Apache License, Version 2.0](LICENSE).
