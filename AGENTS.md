# ShiftIdentity

Identity for the Shift Framework: users, sign-in, tokens and access trees for ASP.NET Core and Blazor, plus the
JavaScript client Login JS. Like the other framework repositories, it is developed through ShiftTemplates'
`StockPlusPlus.sln`. It targets .NET 11.

## Build and test

| Command | Runs |
|---|---|
| `dotnet test ShiftIdentity.Tests` | The fast server tests, with no database. |
| `dotnet test ShiftIdentity.Tests.LongRunning` | The SQL Server tests. Start the database first with `eng/Start-IdentitySql.ps1`. |
| `npm ci` then `npm test` in `clients/login-js` | Login JS's type check and unit tests. |

## Server and Login JS change together

Login JS (`clients/login-js`) reads the server's wire types, routes and answers from two generated files:
`src/generated/identity.ts` and `test/fixtures/wire.json`. `clients/LoginJsGenerator` writes them from the C# code each
time it is built. Never edit them by hand.

When a change touches a type marked `[TypeScriptModel]` or a type it uses, a kind of `AuthOutcome`, a route in
`ShiftIdentity.AspNetCore/Endpoints/IdentityRoutes.cs`, or the status codes in `AdmissionEndpoints.StatusOf`:

1. Build `clients/LoginJsGenerator`. When the generated files change, the build runs `npm test` in `clients/login-js`
   and fails when Login JS no longer fits them.
2. Update Login JS in the same change, and commit the files the generator rewrote.

A new request type Login JS sends gets `[TypeScriptModel]`, and a new route goes in `IdentityRoutes.cs`.

## ShiftIdentity and ShiftIdentity.Auth.AspNetCore answer alike

The two servers take the same sign-in requests and give the same answers, status codes and headers.
`ShiftIdentity.Auth.AspNetCore.Tests/Contract/SignInContract.cs` runs the same flows on both and compares them with
`sign-in-contract.txt`, recorded from ShiftIdentity. `ShiftIdentity.Tests/Sqlite/v2-wire.txt` records every answer of
ShiftIdentity's own routes. ShiftIdentity's requests, answers, status codes and logic stay as they are: when the two differ,
change the package.

Both run one sign-in logic, in `ShiftIdentity.Auth/Flows`: the password step, a password change, a code of the
authenticator, adding, replacing and turning it off, refresh, sign-out, the device sign-outs, device sign-in (a screen
that a phone approves) and the way to Google or Microsoft and back. A flow does not know where a
step is kept between two requests: ShiftIdentity stores it (`AuthenticationOperation`), the package gives the client an
encrypted handle (`AuthOperation`). ShiftIdentity derives from each flow (`Identity*Flow` in
`ShiftIdentity.AspNetCore/Services`) for what is its own: its transaction, its checks, its audit rows and its answers. A rule
that holds for both goes in the shared flow, and one that is only ShiftIdentity's in its derived class. Never write a second
copy of a step.

The endpoint classes are the package's too, for every route both have (`AuthoritySignInEndpoints` lists them): the login and its
steps, refresh, logout, the devices, the password change, the authenticator, device sign-in and the sign-in with Google and
Microsoft by redirect. They run as `SignInEndpoint<User, UserSession, …>`
and its neighbours. An endpoint asks its host through `AuthEndpointHost`: the package's is `AccountServices`, ShiftIdentity's is
`IdentityEndpointHost`, whose answers are in `AuthorityAnswers.cs`. What takes the account's lock is one question to the host
(`SignInAsync`, `CompletePasswordChangeAsync`), because ShiftIdentity proves, asks for the next step and starts the session in
one transaction. `AuthorityAnswerFilter` makes a refusal of the package ShiftIdentity's own. A route both have takes the package's class and gets what differs from the host, not a class of its own.
Only generic flows (`AuthSignOutFlow<User, UserSession>`) are registered for ShiftIdentity: a host may run both sign-ins, and
one without type arguments would replace the other's. A step of a flow without type arguments (`AuthAuthenticatorFlow`) runs
in a method of the host, such as `TurnOffMfaAsync`.
