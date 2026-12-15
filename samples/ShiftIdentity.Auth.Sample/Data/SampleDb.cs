using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftEntity.Core;
using ShiftSoftware.ShiftEntity.EFCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Challenges;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;

namespace ShiftIdentity.Auth.Sample.Data;

/// <summary>The sample's account: its own entity, with the columns the package asks for and its own.</summary>
public class Customer : ShiftEntity<Customer>, IPhoneAuthAccount, IPasswordAuthAccount
{
    public string? Phone { get; set; }

    public byte[] PasswordHash { get; set; } = [];

    public byte[] Salt { get; set; } = [];

    public bool RequireChangePassword { get; set; }

    public bool CanSignIn => !IsDeleted;

    // The sample's own columns: the package never reads them.
    public string? City { get; set; }

    public string PreferredLanguage { get; set; } = "en";
}

/// <summary>A signed-in device of a customer.</summary>
public class CustomerSession : AuthSession<CustomerSession>;

/// <summary>The sample's one context: its accounts and the package's tables.</summary>
public class SampleDb(DbContextOptions<SampleDb> options) : ShiftDbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();

    public DbSet<CustomerSession> CustomerSessions => Set<CustomerSession>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // True when the sample runs, false in its tests, which use SQLite. A host only on SQL Server leaves these out:
        // true is the default.
        var sqlServer = Database.IsSqlServer();

        modelBuilder.ConfigureAuthSessions<CustomerSession, Customer>(new() { ForSqlServer = sqlServer });
        modelBuilder.ConfigureAuthIdentifiers<Customer>(new() { ForSqlServer = sqlServer });
        modelBuilder.ConfigureAuthChallenges(new() { ForSqlServer = sqlServer });
        modelBuilder.ConfigureAuthThrottle(forSqlServer: sqlServer);
    }
}
