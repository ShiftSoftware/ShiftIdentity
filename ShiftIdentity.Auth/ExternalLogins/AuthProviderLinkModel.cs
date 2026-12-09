using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Data;

namespace ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;

/// <summary>Where the provider link table lives in the host's database.</summary>
public sealed class AuthProviderLinkTable
{
    /// <summary>The table's name.</summary>
    public string Name { get; init; } = "AuthProviderLinks";

    /// <summary>The table's schema, or null for the database's default.</summary>
    public string? Schema { get; init; }

    /// <summary>The column of <see cref="AuthProviderLink.AccountID"/>.</summary>
    public string AccountColumn { get; init; } = "AccountID";

    /// <summary>The name of the table's check constraint (SQL Server only).</summary>
    public string CheckConstraint { get; init; } = "CK_AuthProviderLink";

    /// <summary>
    /// True: every link is tied to the account's email (<see cref="AuthProviderLink.HoldsFor(long, string?)"/>), and the
    /// check refuses a link without an email lookup key. False, for a host whose accounts may have no email: a link holds
    /// for its account alone (<see cref="AuthProviderLink.HoldsFor(long)"/>) and the email columns may be null; the check
    /// still refuses an empty lookup key, so a link without an email has one spelling.
    /// </summary>
    public bool RequireEmail { get; init; } = true;

    /// <summary>
    /// True when the context runs on SQL Server: the check constraint and binary collations on the identifiers.
    /// Otherwise neither, and the times are stored as UTC ticks so they sort by instant on any database.
    /// </summary>
    public bool ForSqlServer { get; init; } = true;
}

/// <summary>Puts the provider link table into a host's model.</summary>
public static class AuthProviderLinkModel
{
    /// <summary>
    /// Maps <see cref="AuthProviderLink"/>, with a foreign key to <typeparamref name="TAccount"/>'s key. Calling it again
    /// on a model that already has the table changes nothing.
    /// </summary>
    public static ModelBuilder ConfigureAuthProviderLinks<TAccount>(this ModelBuilder builder, AuthProviderLinkTable? table = null)
        where TAccount : class, IAuthAccount
    {
        table ??= new();

        ArgumentException.ThrowIfNullOrEmpty(table.Name);
        ArgumentException.ThrowIfNullOrEmpty(table.AccountColumn);

        if (builder.Model.FindEntityType(typeof(AuthProviderLink))?.FindPrimaryKey() is not null)
            return builder;

        builder.Entity<AuthProviderLink>(e =>
        {
            if (table.ForSqlServer)
            {
                e.ToTable(table.Name, table.Schema, t => t.HasCheckConstraint(table.CheckConstraint, CheckOf(table)));
            }
            else
            {
                e.ToTable(table.Name, table.Schema);
            }

            e.HasKey(x => x.ID);
            e.Property(x => x.AccountID).HasColumnName(table.AccountColumn);

            e.HasOne<TAccount>()
                .WithMany()
                .HasForeignKey(x => x.AccountID)
                .OnDelete(DeleteBehavior.Restrict);

            var tenant = e.Property(x => x.TenantID).HasMaxLength(64);
            var subject = e.Property(x => x.ObjectID).HasMaxLength(255);
            var emailKey = e.Property(x => x.EmailLookupKey).HasMaxLength(255);
            var email = e.Property(x => x.Email).HasMaxLength(255);

            if (table.RequireEmail)
            {
                emailKey.IsRequired();
                email.IsRequired();
            }

            if (table.ForSqlServer)
            {
                // Identifiers compare byte for byte: a provider's subject or a lookup key that differs in case is another one.
                tenant.UseCollation("Latin1_General_100_BIN2");
                subject.UseCollation("Latin1_General_100_BIN2");
                emailKey.UseCollation("Latin1_General_100_BIN2");
            }
            else
            {
                e.Property(x => x.CreatedAt).HasConversion(AuthDatabase.UtcTicks);
                e.Property(x => x.LastUsedAt).HasConversion(AuthDatabase.UtcTicks);
            }

            // One provider identity reaches one account. An account may have several.
            e.HasIndex(x => new { x.Provider, x.TenantID, x.ObjectID }).IsUnique();
            e.HasIndex(x => x.AccountID);
        });

        return builder;
    }

    // ShiftIdentity's table, with the defaults, keeps the exact check it has always had.
    private static string CheckOf(AuthProviderLinkTable table)
    {
        const string check = "[Provider] IN (1, 2) AND DATALENGTH([TenantID]) > 0 AND DATALENGTH([ObjectID]) > 0";

        return table.RequireEmail
            ? check + " AND DATALENGTH([EmailLookupKey]) > 0"
            : check + " AND ([EmailLookupKey] IS NULL OR DATALENGTH([EmailLookupKey]) > 0)";
    }
}
