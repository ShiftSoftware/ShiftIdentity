using Microsoft.EntityFrameworkCore;
using Scalar.AspNetCore;
using ShiftIdentity.Auth.Sample.Data;
using ShiftIdentity.Auth.Sample.Endpoints;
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

        // The sample sends no codes yet, so nobody can prove a phone or an email: an account signs in without it.
        o.Password.VerifiedOnly = false;

        // A customer can add an authenticator app, and signs in with its code after the password from then on. To change
        // the key, add a second one, make it active, and keep this one for the secrets it encrypted.
        o.Mfa.Enabled = true;
        o.Mfa.AppName = "ShiftIdentity.Auth sample";
        o.Mfa.ActiveKeyId = "mfa-1";
        o.Mfa.Keys["mfa-1"] = settings["MfaKey"] ?? "";
    })
    .Replace<CustomerRegister>()
    .Replace<CustomerMe>()
    .Replace<CustomerUpdateMe>();

var app = builder.Build();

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

app.MapOpenApi();
app.MapScalarApiReference();

app.MapShiftAuthEndpoints<Customer, CustomerSession>()
    .WithTags("Auth");

app.MapGet("/", () => Results.Redirect("/scalar")).ExcludeFromDescription();

app.Run();

/// <summary>The sample's entry point, public for its tests.</summary>
public partial class Program;
