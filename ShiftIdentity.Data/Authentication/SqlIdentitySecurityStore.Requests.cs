using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;

namespace ShiftSoftware.ShiftIdentity.Data.Authentication;

public sealed partial class SqlIdentitySecurityStore
{
    public async Task<SecurityEmailLookup?> ResolveSecurityEmailAsync(string identifier, CancellationToken ct)
    {
        try
        {
            var key = RecoveryContact.Key(identifier);

            if (key.Length is 0 or > 255)
                return null;

            // Keys are explicitly initialized with the opted-in authority, never inferred on a request.
            var ids = await db.Set<UserSecurityState>()
                .AsNoTracking()
                .Where(x => x.UsernameLookupKey == key || x.EmailLookupKey == key)
                .Select(x => x.UserID)
                .Take(2)
                .ToArrayAsync(ct);

            if (ids.Length == 1)
                return new(ids[0], key);

            if (ids.Length > 1)
            {
                db.Set<AuthenticationAuditEvent>().Add(new()
                {
                    Outcome = "AmbiguousSecurityEmailRequest",
                    CreatedAt = DateTimeOffset.UtcNow,
                });

                await db.SaveChangesAsync(ct);
            }

            return null;
        }
        catch (SqlException e)
        {
            throw new IdentitySecurityUnavailableException("Identity lookup unavailable.", e);
        }
        catch (DbUpdateException e)
        {
            throw new IdentitySecurityUnavailableException("Identity lookup audit unavailable.", e);
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    public async Task<bool> RecheckSecurityEmailAsync(SecurityEmailLookup lookup, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Security-email lookup must be checked inside admission.");

        try
        {
            // Range locks on both unique indexes prevent a cross-field match being introduced before commit.
            var usernames = await Hinted<UserSecurityState>(
                    "HOLDLOCK",
                    nameof(UserSecurityState.UsernameLookupKey),
                    lookup.Key,
                    indexOn: nameof(UserSecurityState.UsernameLookupKey))
                .AsNoTracking()
                .ToArrayAsync(ct);

            var emails = await Hinted<UserSecurityState>(
                    "HOLDLOCK",
                    nameof(UserSecurityState.EmailLookupKey),
                    lookup.Key,
                    indexOn: nameof(UserSecurityState.EmailLookupKey))
                .AsNoTracking()
                .ToArrayAsync(ct);

            var matches = usernames.Concat(emails).DistinctBy(x => x.UserID).ToArray();

            if (matches.Length != 1 || matches[0].UserID != lookup.UserID)
            {
                if (matches.Length > 1)
                {
                    db.Set<AuthenticationAuditEvent>().Add(new()
                    {
                        Outcome = "AmbiguousSecurityEmailRequest",
                        CreatedAt = DateTimeOffset.UtcNow,
                    });
                }

                return false;
            }

            var user = await db.Users
                .IgnoreQueryFilters()
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.ID == lookup.UserID, ct);

            return user is not null &&
                RecoveryContact.LookupMatches(user, matches[0]) &&
                (RecoveryContact.Key(user.Username) == lookup.Key || RecoveryContact.Key(user.Email) == lookup.Key);
        }
        catch (SqlException e)
        {
            throw new IdentitySecurityUnavailableException("Identity lookup recheck unavailable.", e);
        }
    }

    public async Task<bool> ConsumeIngressAsync(string key, int limit, TimeSpan window, CancellationToken ct,
        string? refusalAudit = null)
    {
        if (Memory is not null && !Memory.Allows(key, limit, Clock))
            return false;

        db.ChangeTracker.Clear();

        // On the first refusal of a window, one audit row, which names no user, identifier or address.
        Action<DbContext>? onFirstRefusal = null;

        if (refusalAudit is not null)
        {
            onFirstRefusal = context => context.Set<AuthenticationAuditEvent>().Add(new()
            {
                Outcome = refusalAudit,
                CreatedAt = Clock.GetUtcNow(),
            });
        }

        try
        {
            // The package's throttle: its own transaction and the SQL Server lock on the key. The key is a digest (AuthThrottleKeys).
            return await Throttle.ConsumeAsync(key, limit, window, ct, onFirstRefusal);
        }
        catch (AuthThrottleUnavailableException e)
        {
            throw new IdentitySecurityUnavailableException("Delivery limit unavailable.", e.InnerException);
        }
        catch (IOException e)
        {
            // The connection was lost while the count was saved.
            throw new IdentitySecurityUnavailableException("Delivery limit unavailable.", e);
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }
}
