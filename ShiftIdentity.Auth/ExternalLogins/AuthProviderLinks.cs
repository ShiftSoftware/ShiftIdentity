using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using ShiftSoftware.ShiftIdentity.Auth.Data;

namespace ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;

/// <summary>Reads the provider link table (<see cref="AuthProviderLinkModel.ConfigureAuthProviderLinks"/>) of a host's context.</summary>
public static class AuthProviderLinks
{
    /// <summary>
    /// The link of one provider identity, tracked, for a sign-in that may create, move or touch it. It must run inside the
    /// caller's transaction: on SQL Server the row (or its absence) stays locked to the end of that transaction
    /// (<c>UPDLOCK, HOLDLOCK</c>), so two first sign-ins of one identity cannot both create it. Elsewhere it is a plain
    /// query, and the unique index refuses the second create.
    /// </summary>
    public static async Task<AuthProviderLink?> ReadForUpdateAsync(DbContext db, AuthProvider provider, string tenantID, string objectID,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);

        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A provider link is read for change only inside the caller's transaction.");

        if (!AuthDatabase.IsSqlServer(db))
        {
            return await db.Set<AuthProviderLink>()
                .SingleOrDefaultAsync(x => x.Provider == provider && x.TenantID == tenantID && x.ObjectID == objectID, cancellationToken);
        }

        // Names come from the EF model and the columns are listed: a temporal mapping hides its period columns from SELECT *.
        var entity = db.Model.FindEntityType(typeof(AuthProviderLink))!;
        var table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());

        string Column(string property) => entity.FindProperty(property)!.GetColumnName(table)!;

        var columns = string.Join(", ", entity.GetProperties()
            .Select(x => x.GetColumnName(table))
            .Where(x => x is not null)
            .Distinct(StringComparer.Ordinal)
            .Select(x => $"[{x}]"));

        var sql =
            $"SELECT {columns} FROM [{entity.GetSchema() ?? "dbo"}].[{table.Name}] WITH (UPDLOCK, HOLDLOCK) " +
            $"WHERE [{Column(nameof(AuthProviderLink.Provider))}] = {{0}} " +
            $"AND [{Column(nameof(AuthProviderLink.TenantID))}] = {{1}} " +
            $"AND [{Column(nameof(AuthProviderLink.ObjectID))}] = {{2}}";

        // Only names from the model are concatenated; the values are parameters.
#pragma warning disable EF1003
        return await db.Set<AuthProviderLink>()
            .FromSqlRaw(sql, (int)provider, tenantID, objectID)
            .SingleOrDefaultAsync(cancellationToken);
#pragma warning restore EF1003
    }

    /// <summary>
    /// Every link of an account, oldest first, not tracked. Stale links (made for an email the account no longer has)
    /// are included: filter with <see cref="AuthProviderLink.HoldsFor(long, string?)"/> to list only those that sign in.
    /// </summary>
    public static async Task<IReadOnlyList<AuthProviderLink>> ListAsync(DbContext db, long accountID, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);

        return await db.Set<AuthProviderLink>()
            .AsNoTracking()
            .Where(x => x.AccountID == accountID)
            .OrderBy(x => x.CreatedAt)
            .ToListAsync(cancellationToken);
    }
}
