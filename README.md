# ShiftIdentity

Identity and authentication for the Shift Framework.

## Auth pages

The Identity dashboard's auth screens (sign-in, app consent, device sign-in, password reset and email verification:
`Identity/login`, `Identity/Auth/AuthCode`, `Identity/device`, `Identity/ResetPassword`, `Identity/VerifyEmail`,
`Identity/SendResetPasswordLink`, `Identity/SendEmailVerificationLink`) are one static page,
`ShiftIdentity.Dashboard.Blazor/wwwroot/auth/`. It does not start Blazor. The page is plain HTML and CSS;
[shift-login-js](https://github.com/ShiftSoftware/login-js) runs every flow on it with `mountAuthPages()`, loaded from
`https://cdn.jsdelivr.net/npm/shift-login-js@latest/dist/auth-pages/index.js`, and writes the session where the
dashboard reads it.

The page is served at `/_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/auth/index.html`. Send the routes above to it without a redirect:

- **Azure Static Web Apps:** add rewrites to `staticwebapp.config.json`, before the `navigationFallback`:

  ```json
  "routes": [
    { "route": "/Identity/login", "rewrite": "/_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/auth/index.html" },
    { "route": "/Identity/Auth/AuthCode", "rewrite": "/_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/auth/index.html" },
    { "route": "/Identity/device", "rewrite": "/_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/auth/index.html" },
    { "route": "/Identity/ResetPassword*", "rewrite": "/_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/auth/index.html" },
    { "route": "/Identity/VerifyEmail", "rewrite": "/_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/auth/index.html" },
    { "route": "/Identity/SendResetPasswordLink", "rewrite": "/_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/auth/index.html" },
    { "route": "/Identity/SendEmailVerificationLink", "rewrite": "/_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/auth/index.html" }
  ]
  ```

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
  "fonts": [
    { "family": "Brand Text", "src": "/fonts/BrandText-Regular.woff2", "weight": 400 },
    { "family": "Brand Text", "src": "/fonts/BrandText-Bold.woff2", "weight": 700 }
  ],
  "languages": [
    { "culture": "en-US", "label": "English" },
    { "culture": "ar-IQ", "label": "العربية", "rtl": true },
    { "culture": "ru-RU", "label": "Русский", "font": "Brand Text", "headingFont": "Brand Text", "strings": "/i18n/ru.json" }
  ]
}
```

- `cookieDomain`: `true` when the dashboard keeps its refresh token in a cookie (its `CookieDomain` option is set); the
  page then uses the `CookieDomain` from the same settings file. A string sets the domain directly.
- `languages`: without it the page is English only. Arabic, Kurdish and Russian texts come with login-js; a language's
  `strings` is a JSON file of `"English text": "translation"` pairs that adds to them or replaces them.
- `fonts` registers the host's own font files; a language's `font` and `headingFont` use them. Arabic-script text uses
  Noto Kufi Arabic.
- `api`, `helpGuideUrl`: set these only to override the settings file.

To change the look, restyle the page with CSS, or copy `auth/index.html` into the host and rewrite the routes to the copy.
The script finds its parts by their `data-screen`, `data-form`, `data-part` and `data-action` attributes.

## Licence and ownership

Copyright 2023-2026 Shift Software Company for General Trading and Information Technology Ltd. Licensed under the [Apache License, Version 2.0](LICENSE).

The open-source components here stay open source when they are installed in a customer's own application. See [Licence and ownership](LICENSING.md).
