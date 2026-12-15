using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftEntity.Core;
using ShiftSoftware.ShiftEntity.Model.Dtos;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Accounts;

/// <summary>
/// The endpoints' default account store for a ShiftEntity account: it finds, adds and saves through a ShiftRepository, so
/// the repository's audit fields and the host's own repository code apply to register and sign-in too. A host changes it
/// by deriving from it and naming its class with <c>UseAccountStore&lt;T&gt;()</c>.
/// </summary>
/// <remarks>
/// Lookups skip the repository's data-level access: sign-in and register have no signed-in user whose access could
/// apply. The context's global query filters still apply. A soft-deleted account is found, as ShiftRepository finds one;
/// the account's own <see cref="IAuthAccount.CanSignIn"/> is what keeps it from signing in.
/// </remarks>
public class ShiftRepositoryAccountStore<TAccount, TListDTO, TViewDTO> : IAuthAccountStore<TAccount>
    where TAccount : ShiftEntity<TAccount>, IAuthAccount, new()
    where TListDTO : ShiftEntityDTOBase
{
    /// <param name="repository">The repository for the account; created for the request, on the request's context.</param>
    public ShiftRepositoryAccountStore(IShiftRepositoryAsync<TAccount, TListDTO, TViewDTO> repository)
    {
        ArgumentNullException.ThrowIfNull(repository);

        Repository = repository;
    }

    /// <summary>The repository the store works through.</summary>
    protected IShiftRepositoryAsync<TAccount, TListDTO, TViewDTO> Repository { get; }

    /// <inheritdoc/>
    public virtual TAccount New()
    {
        return new();
    }

    /// <inheritdoc/>
    public virtual async Task<TAccount?> FindAsync(long id, CancellationToken cancellationToken)
    {
        if (id <= 0)
            return null;

        return await Repository.FindAsync(id, null, disableDefaultDataLevelAccess: true, disableGlobalFilters: false);
    }

    /// <inheritdoc/>
    public virtual async Task AddAsync(TAccount account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);

        Repository.Add(account);

        await Repository.SaveChangesAsync();
    }

    /// <inheritdoc/>
    public virtual async Task UpdateAsync(TAccount account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);

        // An account found through this store is tracked already; one built elsewhere is attached first.
        if (Repository is ShiftRepositoryBase { } repository
            && repository.GetDbContext() is DbContext db
            && db.Entry(account).State == EntityState.Detached)
        {
            db.Update(account);
        }

        await Repository.SaveChangesAsync();
    }
}
