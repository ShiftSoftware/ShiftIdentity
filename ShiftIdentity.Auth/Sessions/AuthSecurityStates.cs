using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;

namespace ShiftSoftware.ShiftIdentity.Auth.Sessions;

/// <summary>Reads an account's security version from the host's security-state table.</summary>
internal static class AuthSecurityStates
{
    internal static Func<DbContext, long, CancellationToken, Task<long?>> VersionReader<TState>() where TState : class, IAuthSecurityState =>
        (db, accountID, cancellationToken) => ReadVersionAsync<TState>(db, accountID, cancellationToken);

    private static async Task<long?> ReadVersionAsync<TState>(DbContext db, long accountID, CancellationToken cancellationToken)
        where TState : class, IAuthSecurityState
    {
        var key = KeyOf(db, typeof(TState));

        return await db.Set<TState>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(x => EF.Property<long>(x, key) == accountID)
            .Select(x => (long?)x.SecurityVersion)
            .SingleOrDefaultAsync(cancellationToken);
    }

    // The row is keyed by the account ID, whatever the host named the column.
    private static string KeyOf(DbContext db, Type state)
    {
        var key = db.Model.FindEntityType(state)?.FindPrimaryKey();

        if (key is not { Properties: [{ ClrType: var type } property] } || type != typeof(long))
            throw new InvalidOperationException($"The security state {state.Name} must be an entity keyed by the account ID alone (a long).");

        return property.Name;
    }
}
