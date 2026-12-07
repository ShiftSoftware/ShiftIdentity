using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ShiftSoftware.ShiftIdentity.Auth.Throttling;

/// <summary>Puts the throttle table into a host's model.</summary>
public static class AuthThrottleModel
{
    /// <summary>
    /// Maps <see cref="AuthThrottleBucket"/> to <paramref name="table"/> in <paramref name="schema"/>. Calling it again on
    /// a model that already has the table changes nothing.
    /// </summary>
    /// <param name="builder">The host's model.</param>
    /// <param name="table">The table's name; ShiftIdentity's is <c>AuthThrottleBuckets</c>.</param>
    /// <param name="schema">The table's schema, or null for the database's default.</param>
    /// <param name="forSqlServer">
    /// True when the context runs on SQL Server: the row version is a <c>rowversion</c> column and the count has a check
    /// constraint. Otherwise the row version is a value the throttle sets on every write and the window start is stored
    /// as UTC ticks, so it compares by instant on any database.
    /// </param>
    public static ModelBuilder ConfigureAuthThrottle(this ModelBuilder builder, string table = "AuthThrottleBuckets", string? schema = null,
        bool forSqlServer = true)
    {
        ArgumentException.ThrowIfNullOrEmpty(table);
        if (builder.Model.FindEntityType(typeof(AuthThrottleBucket))?.FindPrimaryKey() is not null) return builder;
        builder.Entity<AuthThrottleBucket>(e =>
        {
            if (forSqlServer)
                e.ToTable(table, schema, t => t.HasCheckConstraint("CK_AuthThrottleBucket", "[Count] >= 0"));
            else
                e.ToTable(table, schema);
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(AuthThrottle.MaxKeyLength);
            if (forSqlServer)
                e.Property(x => x.RowVersion).IsRowVersion();
            else
            {
                e.Property(x => x.RowVersion).IsConcurrencyToken().ValueGeneratedNever();
                e.Property(x => x.WindowStart).HasConversion(UtcTicks);
            }
            e.HasIndex(x => x.WindowStart);
        });
        return builder;
    }

    private static readonly ValueConverter<DateTimeOffset, long> UtcTicks =
        new(v => v.UtcTicks, v => new DateTimeOffset(v, TimeSpan.Zero));
}
