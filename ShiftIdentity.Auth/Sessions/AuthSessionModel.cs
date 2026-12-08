using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Data;

namespace ShiftSoftware.ShiftIdentity.Auth.Sessions;

/// <summary>Where a host's session table lives, and the names of the columns it already has.</summary>
public sealed class AuthSessionTable
{
    /// <summary>The table's name.</summary>
    public string Name { get; init; } = "AuthSessions";

    /// <summary>The table's schema, or null for the database's default.</summary>
    public string? Schema { get; init; }

    /// <summary>The column of <see cref="AuthSession{T}.AccountID"/>: a host keeps the name its table already has.</summary>
    public string AccountColumn { get; init; } = "AccountID";

    /// <summary>The column of <see cref="AuthSession{T}.DeviceID"/>.</summary>
    public string DeviceColumn { get; init; } = "DeviceID";

    /// <summary>The longest device ID, or null for no limit (a host whose column has none).</summary>
    public int? DeviceIDMaxLength { get; init; } = 200;

    /// <summary>
    /// True when the context runs on SQL Server: a database row version and the check constraint. Otherwise a row version
    /// the package sets on each write, and the times stored as UTC ticks so they compare by instant on any database.
    /// </summary>
    public bool ForSqlServer { get; init; } = true;
}

/// <summary>Puts a host's session table into its model.</summary>
public static class AuthSessionModel
{
    private const string Configured = "ShiftIdentity.Auth:Sessions";

    /// <summary>
    /// Maps the package's part of <typeparamref name="TSession"/>: the column names, the hashes, the row version, the
    /// indexes and the account it belongs to. The host's own fields keep the host's configuration. Calling it again
    /// changes nothing.
    /// </summary>
    public static ModelBuilder ConfigureAuthSessions<TSession, TAccount>(this ModelBuilder builder, AuthSessionTable? table = null)
        where TSession : AuthSession<TSession>
        where TAccount : class, IAuthAccount
    {
        table ??= new();

        ArgumentException.ThrowIfNullOrEmpty(table.Name);
        ArgumentException.ThrowIfNullOrEmpty(table.AccountColumn);
        ArgumentException.ThrowIfNullOrEmpty(table.DeviceColumn);

        // The host's DbSet has already made the type an entity with a key, so a marker says whether this ran.
        var entity = builder.Entity<TSession>();

        if (entity.Metadata.FindAnnotation(Configured) is not null)
            return builder;

        entity.HasAnnotation(Configured, true);

        entity.Property(x => x.AccountID).HasColumnName(table.AccountColumn);
        entity.Property(x => x.DeviceID).HasColumnName(table.DeviceColumn);

        if (table.DeviceIDMaxLength is { } deviceLength)
            entity.Property(x => x.DeviceID).HasMaxLength(deviceLength);

        entity.Property(x => x.RefreshTokenHash).HasMaxLength(32);
        entity.Property(x => x.PreviousRefreshTokenHash).HasMaxLength(32);

        entity.HasOne<TAccount>()
            .WithMany()
            .HasForeignKey(x => x.AccountID)
            .OnDelete(DeleteBehavior.Restrict);

        // A refresh finds its session by the token's hash; the previous hash answers a refresh inside the grace window.
        entity.HasIndex(x => x.RefreshTokenHash).IsUnique();
        entity.HasIndex(x => x.PreviousRefreshTokenHash);
        entity.HasIndex(x => x.AccountID);

        if (table.ForSqlServer)
        {
            entity.ToTable(table.Name, table.Schema, t => t.HasCheckConstraint(
                "CK_" + table.Name + "_Session",
                "([RefreshTokenHash] IS NULL OR DATALENGTH([RefreshTokenHash]) = 32)"
                + " AND ([PreviousRefreshTokenHash] IS NULL OR DATALENGTH([PreviousRefreshTokenHash]) = 32)"
                + " AND (([RevokedAt] IS NULL AND [RevokeReason] IS NULL) OR ([RevokedAt] IS NOT NULL AND [RevokeReason] IS NOT NULL))"));

            entity.Property(x => x.RowVersion).IsRowVersion();
        }
        else
        {
            entity.ToTable(table.Name, table.Schema);

            entity.Property(x => x.RowVersion).IsConcurrencyToken().ValueGeneratedNever();
            entity.Property(x => x.SignedInAt).HasConversion(AuthDatabase.UtcTicks);
            entity.Property(x => x.RotatedAt).HasConversion(AuthDatabase.UtcTicks);
            entity.Property(x => x.LastSeenAt).HasConversion(AuthDatabase.UtcTicks);
            entity.Property(x => x.ExpiresAt).HasConversion(AuthDatabase.UtcTicks);
            entity.Property(x => x.RevokedAt).HasConversion(AuthDatabase.UtcTicks);
            entity.Property(x => x.CreateDate).HasConversion(AuthDatabase.UtcTicks);
            entity.Property(x => x.LastSaveDate).HasConversion(AuthDatabase.UtcTicks);
        }

        return builder;
    }
}
