using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Data;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;

namespace ShiftSoftware.ShiftIdentity.Auth.Challenges;

/// <summary>Where the one-time code table lives in the host's database.</summary>
public sealed class AuthChallengeTable
{
    /// <summary>The table's name.</summary>
    public string Name { get; init; } = "AuthChallenges";

    /// <summary>The table's schema, or null for the database's default.</summary>
    public string? Schema { get; init; }

    /// <summary>
    /// True when the context runs on SQL Server: a database row version and the check constraint. Otherwise a row version
    /// the package sets on each write, and the times stored as UTC ticks so they compare by instant on any database.
    /// </summary>
    public bool ForSqlServer { get; init; } = true;
}

/// <summary>Puts the one-time code table into a host's model.</summary>
public static class AuthChallengeModel
{
    /// <summary>
    /// Maps <see cref="AuthChallenge"/>. <see cref="PhoneCodes"/> also counts sends in the throttle table, so a host maps
    /// that too (<see cref="AuthThrottleModel.ConfigureAuthThrottle"/>). Calling it again on a model that already has the
    /// table changes nothing.
    /// </summary>
    public static ModelBuilder ConfigureAuthChallenges(this ModelBuilder builder, AuthChallengeTable? table = null)
    {
        table ??= new();

        ArgumentException.ThrowIfNullOrEmpty(table.Name);

        if (builder.Model.FindEntityType(typeof(AuthChallenge))?.FindPrimaryKey() is not null)
            return builder;

        builder.Entity<AuthChallenge>(e =>
        {
            if (table.ForSqlServer)
            {
                e.ToTable(table.Name, table.Schema, t => t.HasCheckConstraint(
                    "CK_AuthChallenge",
                    "[Attempts] >= 0 AND [ExpiresAt] > [SentAt] AND [ResendAfter] >= [SentAt] AND ([CodeHash] IS NULL OR DATALENGTH([CodeHash]) = 32)"));
            }
            else
            {
                e.ToTable(table.Name, table.Schema);
            }

            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(AuthThrottle.MaxKeyLength);
            e.Property(x => x.CodeHash).HasMaxLength(32);

            if (table.ForSqlServer)
            {
                e.Property(x => x.RowVersion).IsRowVersion();
            }
            else
            {
                e.Property(x => x.RowVersion).IsConcurrencyToken().ValueGeneratedNever();
                e.Property(x => x.SentAt).HasConversion(AuthDatabase.UtcTicks);
                e.Property(x => x.ResendAfter).HasConversion(AuthDatabase.UtcTicks);
                e.Property(x => x.ExpiresAt).HasConversion(AuthDatabase.UtcTicks);
                e.Property(x => x.UsedAt).HasConversion(AuthDatabase.UtcTicks);
            }

            // Cleanup deletes the oldest expired rows first.
            e.HasIndex(x => x.ExpiresAt);
        });

        return builder;
    }
}
