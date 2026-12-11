using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;

namespace ShiftSoftware.ShiftIdentity.Data.Authentication;

public sealed partial class SqlIdentitySecurityStore : IAuthIdentifierLookup
{
    public IAuthIdentifierLookup Identifiers => this;

    /// <summary>
    /// A username is found by <see cref="Entities.User.Username"/> exactly as sign-in has always found it; an email by
    /// its lookup key, verified when the user's email is. ShiftIdentity takes no phone identifiers.
    /// </summary>
    async Task<AuthIdentifierMatch?> IAuthIdentifierLookup.FindAsync(AuthIdentifierKind kind, string value, CancellationToken ct)
    {
        try
        {
            return kind switch
            {
                AuthIdentifierKind.Username => await FindUsernameAsync(value, ct),
                AuthIdentifierKind.Email => await FindEmailAsync(value, ct),
                _ => null,
            };
        }
        catch (SqlException e)
        {
            throw new IdentitySecurityUnavailableException("Identity store unavailable.", e);
        }
    }

    /// <summary>A username and an email share one set of keys, so either kind is checked against both.</summary>
    Task<bool> IAuthIdentifierLookup.InUseAsync(AuthIdentifierKind kind, string value, long exceptAccountID, CancellationToken ct)
    {
        if (kind is not (AuthIdentifierKind.Username or AuthIdentifierKind.Email))
            throw new NotSupportedException("ShiftIdentity takes no phone identifiers.");

        return IdentifierInUseAsync(value, exceptAccountID, ct);
    }

    // A deleted row never answers, as in the deployed login: a username deleted and added again has two rows.
    private async Task<AuthIdentifierMatch?> FindUsernameAsync(string value, CancellationToken ct)
    {
        var ids = await db.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(x => x.Username == value && !x.IsDeleted)
            .Select(x => x.ID)
            .Take(2)
            .ToListAsync(ct);

        return ids is [var id]
            ? new(id, AuthIdentifierKind.Username, true)
            : null;
    }

    private async Task<AuthIdentifierMatch?> FindEmailAsync(string value, CancellationToken ct)
    {
        var key = RecoveryContact.Key(value);

        if (key.Length is 0 or > 255)
            return null;

        var ids = await db.Set<UserSecurityState>()
            .AsNoTracking()
            .Where(x => x.EmailLookupKey == key)
            .Select(x => x.UserID)
            .Take(2)
            .ToListAsync(ct);

        if (ids is not [var id])
            return null;

        var user = await db.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(x => x.ID == id && !x.IsDeleted)
            .Select(x => new { x.EmailVerified })
            .SingleOrDefaultAsync(ct);

        return user is null
            ? null
            : new(id, AuthIdentifierKind.Email, user.EmailVerified);
    }

    /// <summary>
    /// Range-locks both lookup-key indexes for the proposed value, so a concurrent assignment of the same key
    /// waits for this admission to commit; the unique indexes remain the final guard. Saved username/email
    /// columns cover rows whose keys were never initialized.
    /// </summary>
    public async Task<bool> IdentifierInUseAsync(string value, long exceptUserID, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Identifier uniqueness must be checked inside admission.");

        var key = RecoveryContact.Key(value);

        if (key.Length is 0 or > 255)
            return true;

        try
        {
            var usernames = await Hinted<UserSecurityState>(
                    "HOLDLOCK",
                    nameof(UserSecurityState.UsernameLookupKey),
                    key,
                    indexOn: nameof(UserSecurityState.UsernameLookupKey))
                .AsNoTracking()
                .ToArrayAsync(ct);

            var emails = await Hinted<UserSecurityState>(
                    "HOLDLOCK",
                    nameof(UserSecurityState.EmailLookupKey),
                    key,
                    indexOn: nameof(UserSecurityState.EmailLookupKey))
                .AsNoTracking()
                .ToArrayAsync(ct);

            if (usernames.Concat(emails).Any(x => x.UserID != exceptUserID))
                return true;

            var trimmed = value.Trim();

            return await db.Users
                .IgnoreQueryFilters()
                .AsNoTracking()
                .AnyAsync(x => !x.IsDeleted && x.ID != exceptUserID && (x.Username == trimmed || x.Email == trimmed), ct);
        }
        catch (SqlException e)
        {
            throw new IdentitySecurityUnavailableException("Identifier check unavailable.", e);
        }
    }
}
