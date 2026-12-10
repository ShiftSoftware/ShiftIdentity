using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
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
        entity.Property(x => x.AdoptionKey).HasMaxLength(32);

        ConfigureAccount<TSession, TAccount>(entity);

        // A refresh finds its session by the token's hash; the previous hash answers a refresh inside the grace window.
        entity.HasIndex(x => x.RefreshTokenHash).IsUnique();
        entity.HasIndex(x => x.PreviousRefreshTokenHash);
        entity.HasIndex(x => x.AccountID);

        // One session per adopted sign-in, found by the account and the key.
        entity.HasIndex(x => new { x.AccountID, x.AdoptionKey }).IsUnique();

        if (table.ForSqlServer)
        {
            entity.ToTable(table.Name, table.Schema, t => t.HasCheckConstraint(
                "CK_" + table.Name + "_Session",
                "([RefreshTokenHash] IS NULL OR DATALENGTH([RefreshTokenHash]) = 32)"
                + " AND ([PreviousRefreshTokenHash] IS NULL OR DATALENGTH([PreviousRefreshTokenHash]) = 32)"
                + " AND ([AdoptionKey] IS NULL OR DATALENGTH([AdoptionKey]) = 32)"
                + " AND (([RevokedAt] IS NULL AND [RevokeReason] IS NULL) OR ([RevokedAt] IS NOT NULL AND [RevokeReason] IS NOT NULL))"));

            entity.Property(x => x.RowVersion).IsRowVersion();
        }
        else
        {
            entity.ToTable(table.Name, table.Schema);

            entity.Property(x => x.RowVersion).IsConcurrencyToken().ValueGeneratedNever();
            entity.Property(x => x.SignedInAt).HasConversion(AuthDatabase.UtcTicks);
            entity.Property(x => x.PreviousRefreshTokenValidUntil).HasConversion(AuthDatabase.UtcTicks);
            entity.Property(x => x.RotatedAt).HasConversion(AuthDatabase.UtcTicks);
            entity.Property(x => x.LastSeenAt).HasConversion(AuthDatabase.UtcTicks);
            entity.Property(x => x.ExpiresAt).HasConversion(AuthDatabase.UtcTicks);
            entity.Property(x => x.RevokedAt).HasConversion(AuthDatabase.UtcTicks);
            entity.Property(x => x.CreateDate).HasConversion(AuthDatabase.UtcTicks);
            entity.Property(x => x.LastSaveDate).HasConversion(AuthDatabase.UtcTicks);
        }

        return builder;
    }

    /// <summary>
    /// The session belongs to its account through <see cref="AuthSession{T}.AccountID"/>. When the host's types already
    /// navigate between the two (a reference to the account on the session, a collection of sessions on the account), the
    /// relationship goes through those navigations, so there is one foreign key, not a second one beside the host's.
    /// </summary>
    private static void ConfigureAccount<TSession, TAccount>(EntityTypeBuilder<TSession> entity)
        where TSession : AuthSession<TSession>
        where TAccount : class, IAuthAccount
    {
        var toAccount = typeof(TSession)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(x => x.PropertyType == typeof(TAccount))
            .ToArray();

        var toSessions = typeof(TAccount)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(x => x.PropertyType != typeof(string) && typeof(IEnumerable<TSession>).IsAssignableFrom(x.PropertyType))
            .ToArray();

        if (toAccount.Length > 1 || toSessions.Length > 1)
        {
            throw new InvalidOperationException(
                $"{typeof(TSession).Name} and {typeof(TAccount).Name} navigate to each other in more than one way: keep one navigation each way.");
        }

        var reference = toAccount is [var account]
            ? entity.HasOne<TAccount>(account.Name)
            : entity.HasOne<TAccount>();

        var collection = toSessions is [var sessions]
            ? reference.WithMany(sessions.Name)
            : reference.WithMany();

        collection
            .HasForeignKey(x => x.AccountID)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
