using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Data;

namespace ShiftSoftware.ShiftIdentity.Auth.Accounts;

/// <summary>Where the security-state table lives in the host's database.</summary>
public sealed class AuthSecurityStateTable
{
    /// <summary>The table's name.</summary>
    public string Name { get; init; } = "AuthSecurityStates";

    /// <summary>The table's schema, or null for the database's default.</summary>
    public string? Schema { get; init; }

    /// <summary>
    /// True when the context runs on SQL Server: a database row version and the check constraint. Otherwise a row version
    /// the package sets on each write, and the time stored as UTC ticks so it compares by instant on any database.
    /// </summary>
    public bool ForSqlServer { get; init; } = true;
}

/// <summary>Puts the security-state table into a host's model.</summary>
public static class AuthSecurityStateModel
{
    /// <summary>
    /// Maps <see cref="AuthSecurityState"/>: one row per <typeparamref name="TAccount"/>, keyed by the account's ID and
    /// removed with it. Calling it again changes nothing.
    /// </summary>
    public static ModelBuilder ConfigureAuthSecurityStates<TAccount>(this ModelBuilder builder, AuthSecurityStateTable? table = null)
        where TAccount : class, IAuthAccount
    {
        table ??= new();

        ArgumentException.ThrowIfNullOrEmpty(table.Name);

        if (builder.Model.FindEntityType(typeof(AuthSecurityState))?.FindPrimaryKey() is not null)
            return builder;

        builder.Entity<AuthSecurityState>(e =>
        {
            e.HasKey(x => x.AccountID);
            e.Property(x => x.AccountID).ValueGeneratedNever();

            e.Property(x => x.ProtectedTotpSecret).HasMaxLength(256);

            if (table.ForSqlServer)
            {
                e.ToTable(table.Name, table.Schema, t => t.HasCheckConstraint(
                    "CK_" + table.Name + "_State",
                    "[SecurityVersion] >= 0 AND [FailedProofs] >= 0 AND [FactorGeneration] >= 0 AND " +
                    "(([ProtectedTotpSecret] IS NULL AND [TotpProtectionVersion] = 0) OR " +
                    "([ProtectedTotpSecret] IS NOT NULL AND [TotpProtectionVersion] > 0))"));

                e.Property(x => x.RowVersion).IsRowVersion();
            }
            else
            {
                e.ToTable(table.Name, table.Schema);

                e.Property(x => x.RowVersion).IsConcurrencyToken().ValueGeneratedNever();
                e.Property(x => x.FailureWindowStart).HasConversion(AuthDatabase.UtcTicks);
            }

            e.HasOne<TAccount>()
                .WithOne()
                .HasForeignKey<AuthSecurityState>(x => x.AccountID)
                .OnDelete(DeleteBehavior.Cascade);
        });

        return builder;
    }
}
