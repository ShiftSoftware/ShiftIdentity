# ShiftIdentity

Identity and authentication for the Shift Framework.

## Sign-in page

The Identity dashboard's sign-in screens (`Identity/login`, `Identity/Auth/AuthCode`, `Identity/device`,
`Identity/ResetPassword`, `Identity/VerifyEmail`, `Identity/SendResetPasswordLink`,
`Identity/SendEmailVerificationLink`) are one static page, `ShiftIdentity.Dashboard.Blazor/wwwroot/login/`. It does not
start Blazor. It talks to the Identity API through [shift-login-js](https://github.com/ShiftSoftware/login-js), loaded
from `https://cdn.jsdelivr.net/npm/shift-login-js@latest/`, and writes the session where the dashboard reads it.

The page is served at `/_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/login/index.html`. Send the routes above to
it without a redirect:

- **Azure Static Web Apps:** add rewrites to `staticwebapp.config.json`, before the `navigationFallback`:

  ```json
  "routes": [
    { "route": "/Identity/login", "rewrite": "/_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/login/index.html" },
    { "route": "/Identity/Auth/AuthCode", "rewrite": "/_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/login/index.html" },
    { "route": "/Identity/device", "rewrite": "/_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/login/index.html" },
    { "route": "/Identity/ResetPassword*", "rewrite": "/_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/login/index.html" },
    { "route": "/Identity/VerifyEmail", "rewrite": "/_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/login/index.html" },
    { "route": "/Identity/SendResetPasswordLink", "rewrite": "/_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/login/index.html" },
    { "route": "/Identity/SendEmailVerificationLink", "rewrite": "/_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/login/index.html" }
  ]
  ```

- **ASP.NET Core host:** `app.UseShiftIdentityLoginPage()` after `UseBlazorFrameworkFiles()`.
- **Anything else:** the Blazor app still answers these routes and loads the page itself, at the cost of starting Blazor
  first.

### Branding

Put `identity-login.json` in the host's `wwwroot`. Every field is optional:

```json
{
  "title": "Toyota Iraq Identity",
  "logo": "/img/toyota-logo.png",
  "primaryColor": "#eb0a1e",
  "helpGuideUrl": "https://example.com/sign-in-guide.pdf",
  "footnote": "Shown under the card.",
  "fonts": [
    { "family": "Brand Text", "src": "/fonts/BrandText-Regular.woff2", "weight": 400 },
    { "family": "Brand Text", "src": "/fonts/BrandText-Bold.woff2", "weight": 700 }
  ],
  "languages": [
    { "culture": "en-US", "label": "English" },
    { "culture": "ar-IQ", "label": "العربية", "rtl": true },
    { "culture": "ru-RU", "label": "Русский", "font": "Brand Text", "headingFont": "Brand Text" }
  ],
  "sites": [
    { "origin": "https://identity.example.com", "api": "https://identity-api.example.com/api/", "cookieDomain": "example.com" }
  ]
}
```

`sites` maps the page's origin to its Identity API and, when apps share the session through a cookie, the cookie
domain. Without a match the API is the page's own origin. Without `languages` the page is English only. `fonts` registers the host's own font files; a language's `font` and `headingFont` use them for that language. Arabic-script text uses Noto Kufi Arabic. The page's
translations are built from ShiftFrameworkLocalization with `node eng/login-page-strings.mjs`.

## Licence and ownership

Copyright 2023-2026 Shift Software Company for General Trading and Information Technology Ltd. Licensed under the [Apache License, Version 2.0](LICENSE).

The open-source components here stay open source when they are installed in a customer's own application. See [Licence and ownership](LICENSING.md).
