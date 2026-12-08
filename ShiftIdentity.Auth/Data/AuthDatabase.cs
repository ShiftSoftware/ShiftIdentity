using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ShiftSoftware.ShiftIdentity.Auth.Data;

/// <summary>What the package's tables share about the database they live in.</summary>
internal static class AuthDatabase
{
    /// <summary>What EF's <c>IsSqlServer()</c> checks, without a reference to the SQL Server provider.</summary>
    internal static bool IsSqlServer(DbContext db) => db.Database.ProviderName == "Microsoft.EntityFrameworkCore.SqlServer";

    /// <summary>
    /// A <c>DateTimeOffset</c> as its UTC ticks, off SQL Server: compared and sorted by instant on any database (SQLite
    /// cannot compare or sort the text EF stores otherwise).
    /// </summary>
    internal static readonly ValueConverter<DateTimeOffset, long> UtcTicks =
        new(v => v.UtcTicks, v => new DateTimeOffset(v, TimeSpan.Zero));
}
