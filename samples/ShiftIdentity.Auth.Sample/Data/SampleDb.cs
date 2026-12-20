using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftEntity.EFCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftIdentity.Auth.Sample.Data;

/// <summary>The sample's account: the package's base class, with the phone, the email and the password, and its own columns.</summary>
public class Customer : AuthAccount<Customer>
{
    // The sample's own columns: the package never reads them.
    public string? City { get; set; }

    public string PreferredLanguage { get; set; } = "en";

    /// <summary>Set by the sample's staff. No request of a customer carries it, so a customer cannot change it.</summary>
    public int CreditLimit { get; set; }
}

/// <summary>A signed-in device of a customer.</summary>
public class CustomerSession : AuthSession<CustomerSession>;

/// <summary>The sample's one context: its accounts, and the package's tables, which the registration adds by itself.</summary>
public class SampleDb(DbContextOptions<SampleDb> options) : ShiftDbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();

    public DbSet<CustomerSession> CustomerSessions => Set<CustomerSession>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // The package's tables and the base class's columns are configured in here.
        base.OnModelCreating(modelBuilder);

        // Only the sample's own columns are left.
        modelBuilder.Entity<Customer>(x =>
        {
            x.Property(c => c.City).HasMaxLength(100);
            x.Property(c => c.PreferredLanguage).HasMaxLength(10);
        });
    }
}
