using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Data;

namespace ShiftSoftware.ShiftIdentity.Auth.Accounts;

/// <summary>
/// The rows of <see cref="AuthSecurityState"/> on the host's context: locks an account's row inside the host's
/// transaction, making it when the account has none, and saves it with the rest of the change.
/// </summary>
public sealed class AuthAccountSecurity
{
    private const string LockPrefix = "AuthSecurityState:";

    private readonly DbContext db;
    private readonly string table;

    /// <param name="db">The host's context, whose model has the security-state table.</param>
    /// <exception cref="InvalidOperationException">The model lacks the table.</exception>
    public AuthAccountSecurity(DbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);

        var entity = db.Model.FindEntityType(typeof(AuthSecurityState))
            ?? throw new InvalidOperationException("The security states are not in the context's model: call ConfigureAuthSecurityStates.");

        this.db = db;
        table = entity.GetSchemaQualifiedTableName() ?? nameof(AuthSecurityState);
    }

    /// <summary>The account's state as it is now, not locked and not tracked; a new one when the account has none.</summary>
    public async Task<AuthSecurityState> ReadAsync(long accountID, CancellationToken cancellationToken)
    {
        var state = await db.Set<AuthSecurityState>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.AccountID == accountID, cancellationToken);

        return state ?? new() { AccountID = accountID };
    }

    /// <summary>
    /// Locks the account's state until the open transaction ends, and returns it as it is now, tracked; an account without
    /// one gets a new row. On SQL Server a second caller waits. Elsewhere it does not, and the later of two saves fails with
    /// a <see cref="DbUpdateException"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">No transaction is open.</exception>
    public async Task<AuthSecurityState> LockAsync(long accountID, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("An account's security state is locked inside the host's transaction.");

        await AuthDatabase.LockAsync(db, LockPrefix + table + ":" + accountID, cancellationToken);

        var states = db.Set<AuthSecurityState>();
        var state = await states.FindAsync([accountID], cancellationToken);

        if (state is null)
        {
            state = new() { AccountID = accountID };

            states.Add(state);

            return state;
        }

        // The context may have loaded the row before the lock was taken.
        await db.Entry(state).ReloadAsync(cancellationToken);

        return state;
    }

    /// <summary>Saves the locked state and everything else changed on the context. The host then commits.</summary>
    public Task SaveAsync(AuthSecurityState state, CancellationToken cancellationToken)
    {
        return SaveAsync(state, db.SaveChangesAsync, cancellationToken);
    }

    /// <summary>
    /// Saves the locked state through <paramref name="save"/>, which saves the context its own way: a host's repository for
    /// the account, for a change that is on the account too. What it leaves unsaved is saved after it.
    /// </summary>
    public async Task SaveAsync(AuthSecurityState state, Func<CancellationToken, Task> save, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(save);

        // EF compares the values the caller set only when it looks for changes, and the row version follows the state.
        db.ChangeTracker.DetectChanges();

        AuthDatabase.SetRowVersion(db, state, nameof(AuthSecurityState.RowVersion));

        await save(cancellationToken);

        if (db.ChangeTracker.HasChanges())
            await db.SaveChangesAsync(cancellationToken);
    }
}
