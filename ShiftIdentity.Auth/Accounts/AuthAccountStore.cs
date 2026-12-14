using Microsoft.EntityFrameworkCore;

namespace ShiftSoftware.ShiftIdentity.Auth.Accounts;

/// <summary>
/// The default <see cref="IAuthAccountStore{TAccount}"/>: the account table of the host's own <c>DbContext</c>.
/// Every member is virtual, so a host can change one step (a filter on find, a field set on every new account) and
/// keep the rest.
/// </summary>
/// <remarks>
/// Find returns the row whatever its state, a deleted one included: whether an account may sign in is
/// <see cref="IAuthAccount.CanSignIn"/>, checked by the callers. Add and update save the context, so call them on a
/// context with no other pending changes.
/// </remarks>
/// <typeparam name="TAccount">The host's account entity, with a <c>long</c> key.</typeparam>
public class AuthAccountStore<TAccount> : IAuthAccountStore<TAccount>
    where TAccount : class, IAuthAccount, new()
{
    public AuthAccountStore(DbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);

        if (db.Model.FindEntityType(typeof(TAccount)) is null)
            throw new InvalidOperationException($"The account store needs {typeof(TAccount).Name} in the context's model.");

        Db = db;
    }

    /// <summary>The host's context.</summary>
    protected DbContext Db { get; }

    /// <inheritdoc />
    public virtual TAccount New() => new();

    /// <inheritdoc />
    public virtual async Task<TAccount?> FindAsync(long id, CancellationToken cancellationToken)
    {
        if (id <= 0)
            return null;

        return await Db.Set<TAccount>().FindAsync([id], cancellationToken);
    }

    /// <inheritdoc />
    public virtual async Task AddAsync(TAccount account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);

        Db.Set<TAccount>().Add(account);

        await Db.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public virtual async Task UpdateAsync(TAccount account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);

        if (Db.Entry(account).State == EntityState.Detached)
            Db.Set<TAccount>().Update(account);

        await Db.SaveChangesAsync(cancellationToken);
    }
}
