# ShiftIdentity

Identity for the Shift Framework: users, sign-in, tokens and access trees for ASP.NET Core and Blazor, plus the
JavaScript client Login JS. Like the other framework repositories, it is developed through ShiftTemplates'
`StockPlusPlus.sln`. It targets .NET 11.

## Build and test

| Command | Runs |
|---|---|
| `dotnet test ShiftIdentity.Tests` | The fast server tests, with no database. Includes the Login JS contract check. |
| `dotnet test ShiftIdentity.Tests.LongRunning` | The SQL Server tests. Start the database first with `eng/Start-IdentitySql.ps1`. |
| `npm ci` then `npm test` in `clients/login-js` | Login JS's type check and unit tests. |

## Server and Login JS change together

Login JS (`clients/login-js`) reads the server's wire types, routes and answers from two generated files:
`src/generated/identity.ts` and `test/fixtures/wire.json`. `clients/LoginJsGenerator` writes them from the C# code each
time it is built. Never edit them by hand.

When a change touches a type marked `[TypeScriptModel]` or a type it uses, a kind of `AuthOutcome`, a route in
`ShiftIdentity.AspNetCore/Endpoints/IdentityRoutes.cs`, or the status codes in `AdmissionEndpoints.Result`:

1. Build `clients/LoginJsGenerator` and commit the files it rewrites.
2. Run `npm test` in `clients/login-js`. When it fails, update Login JS in the same change.

ShiftIdentity.Tests fails when the generated files are out of date, and the framework release pipeline runs Login JS's
tests too. A new request type Login JS sends gets `[TypeScriptModel]`, and a new route goes in `IdentityRoutes.cs`.
