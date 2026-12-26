using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Data;

namespace ShiftSoftware.ShiftIdentity.Auth.DeviceSignIn;

/// <summary>Where the table of the device sign-ins lives in the host's database.</summary>
public sealed class AuthDeviceSignInTable
{
    /// <summary>The table's name.</summary>
    public string Name { get; init; } = "AuthDeviceSignIns";

    /// <summary>The table's schema, or null for the database's default.</summary>
    public string? Schema { get; init; }

    /// <summary>
    /// True when the context runs on SQL Server: a database row version and the check constraint. Otherwise a row version the
    /// package sets on each write, and the times stored as UTC ticks so they compare by instant on any database.
    /// </summary>
    public bool ForSqlServer { get; init; } = true;
}

/// <summary>Puts the table of the device sign-ins into a host's model.</summary>
public static class AuthDeviceSignInModel
{
    /// <summary>
    /// Maps <see cref="AuthDeviceSignIn"/>. A row has no account until it is approved, and goes with the account. Calling it
    /// again changes nothing.
    /// </summary>
    public static ModelBuilder ConfigureAuthDeviceSignIns<TAccount>(this ModelBuilder builder, AuthDeviceSignInTable? table = null)
        where TAccount : class, IAuthAccount
    {
        table ??= new();

        ArgumentException.ThrowIfNullOrEmpty(table.Name);

        if (builder.Model.FindEntityType(typeof(AuthDeviceSignIn))?.FindPrimaryKey() is not null)
            return builder;

        builder.Entity<AuthDeviceSignIn>(e =>
        {
            e.HasKey(x => x.ID);
            e.Property(x => x.ID).ValueGeneratedNever();

            e.Property(x => x.DeviceCodeDigest).HasMaxLength(32);
            e.Property(x => x.UserCodeDigest).HasMaxLength(32);
            e.Property(x => x.ClientID).HasMaxLength(64);

            // Unique among the rows that still have their code.
            var userCode = e.HasIndex(x => x.UserCodeDigest).IsUnique();

            // Cleanup deletes the oldest expired rows first.
            e.HasIndex(x => x.ExpiresAt);

            if (table.ForSqlServer)
            {
                e.ToTable(table.Name, table.Schema, t => t.HasCheckConstraint(
                    "CK_" + table.Name + "_State",
                    "[State] BETWEEN 1 AND 5 AND [ExpiresAt] > [CreatedAt] AND [Interval] > 0 AND " +
                    "([State] NOT IN (4, 5) OR ([DeviceCodeDigest] IS NULL AND [UserCodeDigest] IS NULL)) AND " +
                    "([State] <> 2 OR ([AccountID] IS NOT NULL AND [SecurityVersion] IS NOT NULL AND " +
                    "[FactorGeneration] IS NOT NULL AND [AuthenticatedAt] IS NOT NULL))"));

                userCode.HasFilter("[UserCodeDigest] IS NOT NULL");
                e.Property(x => x.RowVersion).IsRowVersion();
            }
            else
            {
                e.ToTable(table.Name, table.Schema);

                e.Property(x => x.RowVersion).IsConcurrencyToken().ValueGeneratedNever();
                e.Property(x => x.AuthenticatedAt).HasConversion(AuthDatabase.UtcTicks);
                e.Property(x => x.CreatedAt).HasConversion(AuthDatabase.UtcTicks);
                e.Property(x => x.ExpiresAt).HasConversion(AuthDatabase.UtcTicks);
                e.Property(x => x.ApprovedAt).HasConversion(AuthDatabase.UtcTicks);
                e.Property(x => x.LastPolledAt).HasConversion(AuthDatabase.UtcTicks);
            }

            e.HasOne<TAccount>()
                .WithMany()
                .HasForeignKey(x => x.AccountID)
                .OnDelete(DeleteBehavior.Cascade);
        });

        return builder;
    }
}
