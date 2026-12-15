using Microsoft.EntityFrameworkCore;
using Scalar.AspNetCore;
using ShiftIdentity.Auth.Sample.Data;
using ShiftSoftware.TypeAuth.AspNetCore.Extensions;

var builder = WebApplication.CreateBuilder(args);

// The local SQL Server Express instance (appsettings.Development.json); the tests put SQLite in its place.
builder.Services.AddDbContext<SampleDb>(o => o.UseSqlServer(builder.Configuration.GetConnectionString("SQLServer")));

// What every ShiftEntity host registers.
builder.Services.AddControllers().AddShiftEntityWeb();
builder.Services.AddTypeAuth();

builder.Services.AddOpenApi();

// The ready-made auth endpoints. The context is named once; the account store is chosen with nothing written: the
// sample has no repository for Customer, so the endpoints work through a plain ShiftRepository for it.
builder.Services.AddShiftAuthEndpoints<SampleDb, Customer, CustomerSession>();

var app = builder.Build();

// The sample makes its database and schema itself when they are missing; a real host uses migrations.
using (var scope = app.Services.CreateScope())
{
    scope.ServiceProvider.GetRequiredService<SampleDb>().Database.EnsureCreated();
}

app.MapOpenApi();
app.MapScalarApiReference();

app.MapShiftAuthEndpoints<Customer, CustomerSession>()
    .WithTags("Auth");

app.MapGet("/", () => Results.Redirect("/scalar")).ExcludeFromDescription();

app.Run();

/// <summary>The sample's entry point, public for its tests.</summary>
public partial class Program;
