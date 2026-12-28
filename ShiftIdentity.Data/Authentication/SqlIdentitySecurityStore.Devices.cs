using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;

namespace ShiftSoftware.ShiftIdentity.Data.Authentication;

public sealed partial class SqlIdentitySecurityStore
{
    public async Task<bool> IngressExhaustedAsync(string key, int limit, TimeSpan window, CancellationToken ct)
    {
        if (Memory is not null && Memory.Refuses(key, limit, Clock))
            return true;

        try
        {
            return await Throttle.ExhaustedAsync(key, limit, window, ct);
        }
        catch (AuthThrottleUnavailableException e)
        {
            throw new IdentitySecurityUnavailableException("Throttle state unavailable.", e.InnerException);
        }
    }

    public async Task<bool> AddDeviceAuthorizationAsync(DeviceAuthorization authorization, CancellationToken ct)
    {
        db.ChangeTracker.Clear();

        try
        {
            db.Set<DeviceAuthorization>().Add(authorization);

            await db.SaveChangesAsync(ct);

            return true;
        }
        // 2601 and 2627: the unique user code index. Another live row holds the same user code.
        catch (DbUpdateException e) when (e.InnerException is SqlException { Number: 2601 or 2627 })
        {
            return false;
        }
        // Any other database: no error numbers. A row that now holds this ID or user code is the same duplicate case.
        catch (DbUpdateException e) when (!db.Database.IsSqlServer())
        {
            db.ChangeTracker.Clear();

            var id = authorization.ID;
            var userCode = authorization.UserCodeDigest;

            if (await db.Set<DeviceAuthorization>()
                    .AsNoTracking()
                    .AnyAsync(x => x.ID == id || (userCode != null && x.UserCodeDigest == userCode), ct))
            {
                return false;
            }

            throw new IdentitySecurityUnavailableException("Device sign-in could not be stored.", e);
        }
        catch (DbUpdateException e)
        {
            throw new IdentitySecurityUnavailableException("Device sign-in could not be stored.", e);
        }
        catch (SqlException e)
        {
            throw new IdentitySecurityUnavailableException("Device sign-in could not be stored.", e);
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    public async Task<DeviceAuthorization?> ReadDeviceAuthorizationAsync(Guid id, CancellationToken ct)
    {
        try
        {
            return await db.Set<DeviceAuthorization>()
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.ID == id, ct);
        }
        catch (SqlException e)
        {
            throw new IdentitySecurityUnavailableException("Device sign-in unavailable.", e);
        }
    }

    public async Task<DeviceAuthorization?> FindDeviceAuthorizationAsync(byte[] userCodeDigest, CancellationToken ct)
    {
        try
        {
            return await db.Set<DeviceAuthorization>()
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.UserCodeDigest == userCodeDigest, ct);
        }
        catch (SqlException e)
        {
            throw new IdentitySecurityUnavailableException("Device sign-in unavailable.", e);
        }
    }

    public async Task<DeviceAuthorization?> LockDeviceAuthorizationAsync(Guid id, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A device sign-in is locked for change only inside admission.");

        try
        {
            return await Hinted<DeviceAuthorization>("UPDLOCK, HOLDLOCK", nameof(DeviceAuthorization.ID), id)
                .SingleOrDefaultAsync(ct);
        }
        catch (SqlException e)
        {
            throw new IdentitySecurityUnavailableException("Device sign-in unavailable.", e);
        }
    }

    public async Task<T> AdmitDeviceAuthorizationAsync<T>(Guid id, Func<DeviceAuthorization?, T> transition, CancellationToken ct)
    {
        // No execution-strategy replay, as for admission: an uncertain commit must not repeat a poll's change.
        db.ChangeTracker.Clear();

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

            var row = await Hinted<DeviceAuthorization>("UPDLOCK, HOLDLOCK", nameof(DeviceAuthorization.ID), id)
                .SingleOrDefaultAsync(ct);

            var result = transition(row);

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            return result;
        }
        catch (DbUpdateConcurrencyException e)
        {
            throw new IdentitySecurityConflictException("Concurrent device sign-in change.", e);
        }
        catch (DbUpdateException e)
        {
            throw new IdentitySecurityUnavailableException("Device sign-in change failed.", e);
        }
        catch (SqlException e)
        {
            throw new IdentitySecurityUnavailableException("Device sign-in unavailable.", e);
        }
        catch (IOException e)
        {
            throw new IdentitySecurityUnavailableException("Device sign-in commit outcome unavailable.", e);
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>
    /// Expires the device sign-ins whose deadline passed (their codes are cleared, a denied one keeps its state) and
    /// removes those that ended more than a day ago, in bounded batches. No account is involved, so no account is locked.
    /// The maintenance loop runs it only on a host that configured device sign-in.
    /// </summary>
    public async Task CleanupDeviceAuthorizationsAsync(CancellationToken ct = default)
    {
        var now = Clock.GetUtcNow();

        var due = await db.Set<DeviceAuthorization>()
            .Where(x => x.ExpiresAt <= now && x.DeviceCodeDigest != null)
            .OrderBy(x => x.ExpiresAt)
            .Select(x => x.ID)
            .Take(100)
            .ToListAsync(ct);

        if (due.Count > 0)
        {
            // A bulk update bypasses the change tracker. SQL Server bumps the row version itself; on any other database the
            // update sets a new one, so a poll or an approval that read the row before this expiry cannot save over it.
            var sqlServer = db.Database.IsSqlServer();

            void RowVersion(UpdateSettersBuilder<DeviceAuthorization> x)
            {
                if (!sqlServer)
                    x.SetProperty(y => y.RowVersion, OtherDatabases.NewRowVersion());
            }

            await db.Set<DeviceAuthorization>()
                .Where(x =>
                    due.Contains(x.ID) &&
                    x.ExpiresAt <= now &&
                    x.State == Core.Authentication.DeviceAuthorizationState.Denied)
                .ExecuteUpdateAsync(
                    x =>
                    {
                        x.SetProperty(y => y.DeviceCodeDigest, (byte[]?)null)
                            .SetProperty(y => y.UserCodeDigest, (byte[]?)null);
                        RowVersion(x);
                    },
                    ct);

            await db.Set<DeviceAuthorization>()
                .Where(x =>
                    due.Contains(x.ID) &&
                    x.ExpiresAt <= now &&
                    (x.State == Core.Authentication.DeviceAuthorizationState.Pending ||
                     x.State == Core.Authentication.DeviceAuthorizationState.Approved))
                .ExecuteUpdateAsync(
                    x =>
                    {
                        x.SetProperty(y => y.State, Core.Authentication.DeviceAuthorizationState.Expired)
                            .SetProperty(y => y.DeviceCodeDigest, (byte[]?)null)
                            .SetProperty(y => y.UserCodeDigest, (byte[]?)null);
                        RowVersion(x);
                    },
                    ct);
        }

        var retentionCutoff = now.AddHours(-24);

        var old = await db.Set<DeviceAuthorization>()
            .Where(x => x.ExpiresAt < retentionCutoff)
            .OrderBy(x => x.ExpiresAt)
            .Select(x => x.ID)
            .Take(100)
            .ToListAsync(ct);

        if (old.Count > 0)
            await db.Set<DeviceAuthorization>().Where(x => old.Contains(x.ID)).ExecuteDeleteAsync(ct);
    }
}
