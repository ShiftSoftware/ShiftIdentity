using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;

namespace ShiftSoftware.ShiftIdentity.Auth.Identifiers;

/// <summary>Where a host's identifier table lives.</summary>
public sealed class AuthIdentifierTable
{
    /// <summary>The table's name.</summary>
    public string Name { get; init; } = "AuthIdentifiers";

    /// <summary>The table's schema, or null for the database's default.</summary>
    public string? Schema { get; init; }

    /// <summary>
    /// True when the context runs on SQL Server: a database row version and the check constraint. Otherwise a row version
    /// the package sets on each write.
    /// </summary>
    public bool ForSqlServer { get; init; } = true;
}

/// <summary>Puts the identifier table into a host's model.</summary>
public static class AuthIdentifierModel
{
    /// <summary>
    /// Maps <see cref="AuthIdentifier"/>: one key per row, unique across every kind, belonging to a
    /// <typeparamref name="TAccount"/> and removed with it. Calling it again changes nothing.
    /// </summary>
    public static ModelBuilder ConfigureAuthIdentifiers<TAccount>(this ModelBuilder builder, AuthIdentifierTable? table = null)
        where TAccount : class, IAuthAccount
    {
        table ??= new();

        ArgumentException.ThrowIfNullOrEmpty(table.Name);

        if (builder.Model.FindEntityType(typeof(AuthIdentifier))?.FindPrimaryKey() is not null)
            return builder;

        builder.Entity<AuthIdentifier>(e =>
        {
            if (table.ForSqlServer)
            {
                e.ToTable(table.Name, table.Schema, t => t.HasCheckConstraint(
                    "CK_" + table.Name + "_Identifier",
                    "[Kind] IN (1, 2, 3) AND LEN([Key]) > 0"));

                e.Property(x => x.RowVersion).IsRowVersion();
            }
            else
            {
                e.ToTable(table.Name, table.Schema);

                e.Property(x => x.RowVersion).IsConcurrencyToken().ValueGeneratedNever();
            }

            e.HasKey(x => x.ID);
            e.Property(x => x.Key).HasMaxLength(AuthIdentifierKeys.MaxKeyLength);

            // One account per key, whatever the kind: an email cannot be another account's username.
            e.HasIndex(x => x.Key).IsUnique();
            e.HasIndex(x => x.AccountID);

            e.HasOne<TAccount>()
                .WithMany()
                .HasForeignKey(x => x.AccountID)
                .OnDelete(DeleteBehavior.Cascade);
        });

        return builder;
    }
}
