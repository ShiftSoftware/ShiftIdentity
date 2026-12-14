namespace ShiftSoftware.ShiftIdentity.Auth.Accounts;

/// <summary>
/// Creates, finds and saves the host's accounts, for code that works on any account type, such as the ready-made
/// endpoints. The account entity stays the host's own: the store only makes a new one, loads one by its ID and saves.
/// <see cref="AuthAccountStore{TAccount}"/> is the default, over the host's <c>DbContext</c>.
/// </summary>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
public interface IAuthAccountStore<TAccount>
    where TAccount : class, IAuthAccount
{
    /// <summary>A new account, not added yet.</summary>
    TAccount New();

    /// <summary>The account with this ID, or null when there is none.</summary>
    Task<TAccount?> FindAsync(long id, CancellationToken cancellationToken);

    /// <summary>Adds a new account and saves it. Its ID is set when this returns.</summary>
    Task AddAsync(TAccount account, CancellationToken cancellationToken);

    /// <summary>Saves the changes made to an account this store found.</summary>
    Task UpdateAsync(TAccount account, CancellationToken cancellationToken);
}
