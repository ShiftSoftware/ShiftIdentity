using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace ShiftSoftware.ShiftIdentity.Data.Authentication;

public sealed partial class SqlIdentitySecurityStore
{
    public async Task<UsedRefreshToken?> FindUsedRefreshTokenAsync(byte[] tokenDigest, CancellationToken ct)
    {
        try
        {
            return await db.Set<UsedRefreshToken>()
                .SingleOrDefaultAsync(x => x.TokenDigest == tokenDigest, ct);
        }
        catch (SqlException e)
        {
            throw new IdentitySecurityUnavailableException("Identity store unavailable.", e);
        }
    }

    public void AddUsedRefreshToken(UsedRefreshToken token) => db.Set<UsedRefreshToken>().Add(token);

    /// <summary>Removes up to 100 used refresh tokens that have expired: an expired token is refused anyway.</summary>
    public async Task CleanupUsedRefreshTokensAsync(CancellationToken ct = default)
    {
        var now = Clock.GetUtcNow();

        var expired = await db.Set<UsedRefreshToken>()
            .Where(x => x.ExpiresAt <= now)
            .OrderBy(x => x.ExpiresAt)
            .Select(x => x.ID)
            .Take(100)
            .ToListAsync(ct);

        if (expired.Count > 0)
            await db.Set<UsedRefreshToken>().Where(x => expired.Contains(x.ID)).ExecuteDeleteAsync(ct);
    }
}
