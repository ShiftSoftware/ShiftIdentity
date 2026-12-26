using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;
using Scalar.AspNetCore;
using ShiftIdentity.Auth.Sample.Codes;
using ShiftIdentity.Auth.Sample.Data;
using ShiftIdentity.Auth.Sample.Endpoints;
using ShiftIdentity.Auth.Sample.Flows;
using ShiftIdentity.Auth.Sample.Localization;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.Flows;
using ShiftSoftware.TypeAuth.AspNetCore.Extensions;

var builder = WebApplication.CreateBuilder(args);

// The local SQL Server Express instance (appsettings.Development.json); the tests put SQLite in its place.
builder.Services.AddDbContext<SampleDb>(o => o.UseSqlServer(builder.Configuration.GetConnectionString("SQLServer")));

// What every ShiftEntity host registers.
builder.Services.AddControllers().AddShiftEntityWeb();
builder.Services.AddTypeAuth();

builder.Services.AddOpenApi();

// The ready-made auth endpoints: the context, the account and the session are named once, here. The package's tables go
// into the context's model by themselves, and the endpoints work through a plain ShiftRepository for Customer, because
// the sample has none of its own.
builder.Services
    .AddShiftAuthEndpoints<SampleDb, Customer, CustomerSession>(o =>
    {
        var settings = builder.Configuration.GetSection("Auth");

        o.Sessions.Issuer = settings["Issuer"] ?? "";
        o.Sessions.RefreshTokenKey = Convert.FromBase64String(settings["RefreshTokenKey"] ?? "");
        o.SigningKeys.PrivateKeyBase64 = settings["PrivateKey"] ?? "";

        // Codes to sign in, to register and to set a forgotten password. The sample's sender writes them to the log. A
        // customer proves their phone or email with one: until then their password does not sign in.
        o.Codes.UsePhone<LogCodeSender>().UseEmail<LogCodeSender>();

        // An app that has the provider's own SDK sends the ID token it got for the client ID. The sample's UI is in a browser,
        // which goes to the provider and comes back (Redirect): that takes the client's secret and the page to come back to. The
        // clients in the development settings belong to nobody, so set your own to sign in, the secrets with user secrets.
        o.Providers.ReturnUri = settings["SignInPage"] ?? "";
        o.Providers.Google.Enabled = true;
        o.Providers.Google.ClientId = settings["GoogleClientId"] ?? "";
        o.Providers.Google.ClientSecret = settings["GoogleClientSecret"] ?? "";
        o.Providers.Google.Redirect = true;
        o.Providers.Microsoft.Enabled = true;
        o.Providers.Microsoft.ClientId = settings["MicrosoftClientId"] ?? "";
        o.Providers.Microsoft.ClientSecret = settings["MicrosoftClientSecret"] ?? "";
        o.Providers.Microsoft.Redirect = true;

        // A customer can add an authenticator app, and signs in with its code after the password from then on. To change
        // the key, add a second one, make it active, and keep this one for the secrets it encrypted.
        o.Mfa.Enabled = true;
        o.Mfa.AppName = "ShiftIdentity.Auth sample";
        o.Mfa.ActiveKeyId = "mfa-1";
        o.Mfa.Keys["mfa-1"] = settings["MfaKey"] ?? "";

        // A screen without a keyboard shows a code, and a customer approves it on their phone: with their password, or with one
        // tap where the phone is signed in. The one tap is off unless a host turns it on, as it is easier to trick someone into.
        o.DeviceSignIn.Enabled = true;
        o.DeviceSignIn.Clients["lobby-screen"] = "Lobby screen";
        o.DeviceSignIn.VerificationUri = settings["DevicePage"] ?? "";
        o.DeviceSignIn.SignedInApproval = true;

        // The answers are in the language the request asks for. The sample's own texts come first; the rest are the
        // package's, in English, Arabic, Kurdish and Russian.
        o.LocalizationResource = typeof(SampleTexts);
    })
    // Each class takes the place of the package's endpoint it derives from.
    .Replace<CustomerRegister>()
    .Replace<CustomerSignIn>()
    .Replace<CustomerMe>()
    .Replace<CustomerUpdateMe>()
    // One of the sample's own, for a signed-in customer.
    .Add<SignOutEverywhere>("SignOutEverywhere", AuthEndpointGroups.Sessions, "POST", "sessions/sign-out-all", signedIn: true);

// One step of the sign-in logic itself, for every endpoint that runs it.
builder.Services.AddScoped<AuthAuthenticatorFlow, CustomerAuthenticatorFlow>();

var app = builder.Build();

// The language of each answer comes from the request's Accept-Language header: English unless it asks for another.
app.UseRequestLocalization(o =>
{
    string[] languages = ["en", "ar-IQ", "ku-IQ", "ru"];

    o.SetDefaultCulture("en");
    o.AddSupportedCultures(languages);
    o.AddSupportedUICultures(languages);
    o.RequestCultureProviders = [new AcceptLanguageHeaderRequestCultureProvider()];
});

// The sample brings its own database up to date when it starts. The migrations are SQL Server's, so the tests' SQLite
// database is made from the model.
using (var scope = app.Services.CreateScope())
{
    var database = scope.ServiceProvider.GetRequiredService<SampleDb>().Database;

    if (database.IsSqlServer())
        database.Migrate();
    else
        database.EnsureCreated();
}

// The sample's UI, from the same address as the API it calls.
app.UseBlazorFrameworkFiles();
app.UseStaticFiles();

app.MapOpenApi();
app.MapScalarApiReference();

// Every part of this is optional: with no options the endpoints are under api/auth, on their default routes.
var auth = app.MapShiftAuthEndpoints<Customer, CustomerSession>(o =>
{
    o.Prefix = "api/account";

    o.Routes[AuthEndpoints.Refresh] = "token/refresh";
    o.Routes[AuthEndpoints.SignOut] = "sign-out";

    // One endpoint, changed as any minimal API endpoint is.
    o.Configure(AuthEndpoints.Register, x => x.WithSummary("Registers a customer, with their city and language."));
});

// What holds for every endpoint goes on their group: a tag here, and a filter or a policy of the host's the same way.
auth.WithTags("Account");

// Every other address is a page of the UI, which finds it itself. One under api is not: it is an endpoint that is not there.
app.Map("/api/{**path}", () => Results.NotFound()).ExcludeFromDescription();
app.MapFallbackToFile("index.html");

app.Run();

/// <summary>The sample's entry point, public for its tests.</summary>
public partial class Program;
