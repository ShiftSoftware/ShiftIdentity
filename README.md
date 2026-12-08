# ShiftIdentity

Identity and authentication for the Shift Framework.

## Auth pages

The Identity dashboard's auth screens (sign-in, app consent, device sign-in, password reset and email verification:
`Identity/login`, `Identity/Auth/AuthCode`, `Identity/device`, `Identity/ResetPassword`, `Identity/VerifyEmail`,
`Identity/SendResetPasswordLink`, `Identity/SendEmailVerificationLink`) are one static page,
`ShiftIdentity.Dashboard.Blazor/wwwroot/auth/`. It does not start Blazor. The page is plain HTML and CSS;
[Login JS](clients/login-js) runs every flow on it with `mountAuthPages()`, loaded from
`https://cdn.jsdelivr.net/npm/@shift-software/login-js@latest/dist/auth-pages/index.js`, and writes the session where the
dashboard reads it.

The page is served at `/_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/auth/index.html`. The routes above reach
it without a redirect:

- **Azure Static Web Apps:** nothing to do. Publishing a project that references `ShiftSoftware.ShiftIdentity.Dashboard.Blazor`
  adds the rewrites to the published `staticwebapp.config.json`. Set the MSBuild property `ShiftIdentityAuthRewrites` to
  `false` to leave the file alone, or `ShiftIdentityAuthPage` to rewrite to the host's own copy of the page.
- **ASP.NET Core host:** `app.UseShiftIdentityAuthPages()` after `UseBlazorFrameworkFiles()`.
- **Anything else:** the Blazor app still answers these routes and loads the page itself, at the cost of starting Blazor
  first.

The page finds its Identity API the way the dashboard does: in the host's `appsettings.*.json`, it takes `BaseURL` and
`HelpGuideUrl` from the file whose `FrontEndBaseUrl` is the page's origin.

### Customizing

Put `identity-auth.json` in the host's `wwwroot`. Every field is optional:

```json
{
  "title": "Toyota Iraq Identity",
  "logo": "/img/toyota-logo.png",
  "primaryColor": "#eb0a1e",
  "footnote": "Shown under the card.",
  "cookieDomain": true,
  "languages": ["en-US", "ar-IQ", "ku-IQ"]
}
```

- `cookieDomain`: `true` when the dashboard keeps its refresh token in a cookie (its `CookieDomain` option is set); the
  page then uses the `CookieDomain` from the same settings file. A string sets the domain directly.
- `languages`: the cultures the page offers, first one the default. Without it the page is English only. English,
  Arabic, Kurdish and Russian come with login-js: names, direction, texts and fonts. A language can also be an object,
  `{ "culture": "tr-TR", "label": "Türkçe", "strings": "/i18n/tr.json" }`, where `strings` is a JSON file of
  `"English text": "translation"` pairs that adds to the built-in texts or replaces them.
- `api`, `helpGuideUrl`: set these only to override the settings file.

To change the look, restyle the page with CSS, or copy `auth/index.html` into the host and point `ShiftIdentityAuthPage` at the copy.
The script finds its parts by their `data-screen`, `data-form`, `data-part` and `data-action` attributes.

## Licence and ownership

Copyright 2023-2026 Shift Software Company for General Trading and Information Technology Ltd. Licensed under the [Apache License, Version 2.0](LICENSE).

The open-source components here stay open source when they are installed in a customer's own application. See [Licence and ownership](LICENSING.md).
