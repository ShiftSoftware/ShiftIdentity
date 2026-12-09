using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Core.Authentication;

namespace ShiftSoftware.ShiftIdentity.Data.Authentication;

public sealed partial class SqlIdentitySecurityStore
{
    public async Task<long?> FindProviderUserAsync(SignInProvider provider, string tenantID, string objectID,
        string? emailLookupKey, CancellationToken ct)
    {
        try
        {
            // A link counts only while its account still has the email it matched; a stale link falls through to the email.
            var stored = (AuthProvider)provider;

            var linkedQuery =
                from link in db.Set<AuthProviderLink>().AsNoTracking()
                join security in db.Set<UserSecurityState>().AsNoTracking() on link.AccountID equals security.UserID
                join user in db.Users.IgnoreQueryFilters().AsNoTracking() on link.AccountID equals user.ID
                where link.Provider == stored &&
                    link.TenantID == tenantID &&
                    link.ObjectID == objectID &&
                    security.EmailLookupKey == link.EmailLookupKey &&
                    !user.IsDeleted
                select (long?)link.AccountID;

            var linked = await linkedQuery.SingleOrDefaultAsync(ct);

            if (linked is not null || string.IsNullOrEmpty(emailLookupKey))
                return linked;

            var matches = await (from security in db.Set<UserSecurityState>().AsNoTracking()
                                 join user in db.Users.IgnoreQueryFilters().AsNoTracking() on security.UserID equals user.ID
                                 where security.EmailLookupKey == emailLookupKey && !user.IsDeleted
                                 select security.UserID).Take(2).ToListAsync(ct);
            return matches.Count == 1 ? matches[0] : null;
        }
        catch (SqlException e) { throw new IdentitySecurityUnavailableException("Identity store unavailable.", e); }
    }

    public async Task<AuthProviderLink?> ReadProviderLinkAsync(SignInProvider provider, string tenantID, string objectID, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A provider link is read for change only inside admission.");

        try
        {
            return await AuthProviderLinks.ReadForUpdateAsync(db, (AuthProvider)provider, tenantID, objectID, ct);
        }
        catch (SqlException e)
        {
            throw new IdentitySecurityUnavailableException("Identity store unavailable.", e);
        }
    }

    public void AddProviderLink(AuthProviderLink link)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A provider link is added only inside admission.");

        db.Set<AuthProviderLink>().Add(link);
    }

    public void RemoveProviderLink(AuthProviderLink link)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A provider link is removed only inside admission.");

        db.Set<AuthProviderLink>().Remove(link);
    }

    public async Task<string?> ReadPublicAppRedirectAsync(string appId, CancellationToken ct)
    {
        try
        {
            var redirects = await db.Set<Entities.App>()
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(x => x.AppId == appId && !x.IsDeleted && x.AppSecret == null)
                .Select(x => new { x.AppId, x.RedirectUri })
                .Take(2)
                .ToListAsync(ct);

            // The database compares without case; an app is named by its exact AppId, as the app-code exchange names it.
            return redirects is [var app] && app.AppId == appId ? app.RedirectUri : null;
        }
        catch (SqlException e)
        {
            throw new IdentitySecurityUnavailableException("Identity store unavailable.", e);
        }
    }

    public async Task<IReadOnlyList<AuthProviderLink>> ReadProviderLinksAsync(long userID, CancellationToken ct)
    {
        try
        {
            return await AuthProviderLinks.ListAsync(db, userID, ct);
        }
        catch (SqlException e)
        {
            throw new IdentitySecurityUnavailableException("Identity store unavailable.", e);
        }
    }
}
