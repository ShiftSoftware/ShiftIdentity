using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Data;

namespace ShiftSoftware.ShiftIdentity.Auth.Identifiers;

/// <summary>What <see cref="AuthIdentifiers.SetAsync"/> did.</summary>
public enum AuthIdentifierSetResult
{
    /// <summary>The account holds the identifier, added or updated.</summary>
    Set,

    /// <summary>The value is not an identifier of the kind.</summary>
    Invalid,

    /// <summary>The key belongs to another account, or to this one under another kind.</summary>
    InUse,
}

/// <summary>
/// The package's identifier table (<see cref="AuthIdentifierModel.ConfigureAuthIdentifiers{TAccount}"/>) on the host's
/// context. The changes go into the context and the host saves them with the rest of its change, in its transaction.
/// </summary>
public sealed class AuthIdentifiers : IAuthIdentifierLookup
{
    // A lock name is at most 255 characters on SQL Server and a key may be as long, so the lock is named by a digest.
    private const string LockPrefix = "AuthIdentifier:";

    private readonly DbContext db;
    private readonly AuthIdentifierKeys keys;

    /// <param name="db">The host's context, whose model has the identifier table.</param>
    /// <param name="keys">The normalisation; without a phone number service when the host takes no phones.</param>
    public AuthIdentifiers(DbContext db, AuthIdentifierKeys? keys = null)
    {
        ArgumentNullException.ThrowIfNull(db);

        this.db = db;
        this.keys = keys ?? new();
    }

    /// <inheritdoc/>
    public async Task<AuthIdentifierMatch?> FindAsync(AuthIdentifierKind kind, string value, CancellationToken cancellationToken)
    {
        var key = keys.Normalize(kind, value);

        if (key is null)
            return null;

        var row = await db.Set<AuthIdentifier>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Key == key && x.Kind == kind, cancellationToken);

        return row is null
            ? null
            : new(row.AccountID, row.Kind, row.Verified);
    }

    /// <inheritdoc/>
    public async Task<bool> InUseAsync(AuthIdentifierKind kind, string value, long exceptAccountID, CancellationToken cancellationToken)
    {
        RequireTransaction();

        var key = keys.Normalize(kind, value);

        if (key is null)
            return true;

        await LockAsync(key, cancellationToken);

        return await db.Set<AuthIdentifier>()
            .AsNoTracking()
            .AnyAsync(x => x.Key == key && x.AccountID != exceptAccountID, cancellationToken);
    }

    /// <summary>
    /// Gives the account the identifier, or sets whether its existing one is verified. Called inside the host's
    /// transaction, which holds the key until it ends; the unique index on the key is the last guard.
    /// </summary>
    /// <param name="accountID">The account.</param>
    /// <param name="kind">What the value is.</param>
    /// <param name="value">The value as typed.</param>
    /// <param name="verified">Whether the account has proven it holds the value; true for a username.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<AuthIdentifierSetResult> SetAsync(
        long accountID,
        AuthIdentifierKind kind,
        string value,
        bool verified,
        CancellationToken cancellationToken)
    {
        RequireTransaction();

        var key = keys.Normalize(kind, value);

        if (key is null)
            return AuthIdentifierSetResult.Invalid;

        await LockAsync(key, cancellationToken);

        var row = await FindRowAsync(key, cancellationToken);

        if (row is null)
        {
            row = new()
            {
                AccountID = accountID,
                Kind = kind,
                Key = key,
                Verified = verified,
            };

            db.Add(row);
        }
        else if (row.AccountID != accountID || row.Kind != kind)
        {
            return AuthIdentifierSetResult.InUse;
        }
        else
        {
            row.Verified = verified;
        }

        AuthDatabase.SetRowVersion(db, row, nameof(AuthIdentifier.RowVersion));

        return AuthIdentifierSetResult.Set;
    }

    /// <summary>Marks the account's identifier verified. False when the account has no such identifier.</summary>
    public async Task<bool> VerifyAsync(long accountID, AuthIdentifierKind kind, string value, CancellationToken cancellationToken)
    {
        var row = await AccountRowAsync(accountID, kind, value, cancellationToken);

        if (row is null)
            return false;

        row.Verified = true;

        AuthDatabase.SetRowVersion(db, row, nameof(AuthIdentifier.RowVersion));

        return true;
    }

    /// <summary>Takes the identifier from the account. False when the account has no such identifier.</summary>
    public async Task<bool> RemoveAsync(long accountID, AuthIdentifierKind kind, string value, CancellationToken cancellationToken)
    {
        var row = await AccountRowAsync(accountID, kind, value, cancellationToken);

        if (row is null)
            return false;

        db.Remove(row);

        return true;
    }

    /// <summary>The account's identifiers, verified or not.</summary>
    public async Task<IReadOnlyList<AuthIdentifier>> ListAsync(long accountID, CancellationToken cancellationToken) =>
        await db.Set<AuthIdentifier>()
            .AsNoTracking()
            .Where(x => x.AccountID == accountID)
            .OrderBy(x => x.Kind)
            .ThenBy(x => x.ID)
            .ToListAsync(cancellationToken);

    private async Task<AuthIdentifier?> AccountRowAsync(
        long accountID,
        AuthIdentifierKind kind,
        string value,
        CancellationToken cancellationToken)
    {
        var key = keys.Normalize(kind, value);

        if (key is null)
            return null;

        var row = await FindRowAsync(key, cancellationToken);

        return row is not null && row.AccountID == accountID && row.Kind == kind
            ? row
            : null;
    }

    // A row the host added or loaded in this change counts before the database's.
    private async Task<AuthIdentifier?> FindRowAsync(string key, CancellationToken cancellationToken)
    {
        var local = db.Set<AuthIdentifier>().Local.FirstOrDefault(x => x.Key == key);

        if (local is not null)
            return db.Entry(local).State == EntityState.Deleted ? null : local;

        return await db.Set<AuthIdentifier>().SingleOrDefaultAsync(x => x.Key == key, cancellationToken);
    }

    private Task LockAsync(string key, CancellationToken cancellationToken)
    {
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

        return AuthDatabase.LockAsync(db, LockPrefix + digest, cancellationToken);
    }

    private void RequireTransaction()
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Identifiers are checked and set inside the host's transaction.");
    }
}
