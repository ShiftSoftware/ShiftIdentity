using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using System.Security.Claims;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;

/// <summary>
/// The claims every access token of the endpoints has, beside the host's: what the token is, as ShiftIdentity's own tokens
/// say it, which its client checks before it takes a session.
/// </summary>
internal sealed class ContractClaims<TAccount>(IAuthClaims<TAccount>? host) : IAuthClaims<TAccount>
    where TAccount : class, IAuthAccount
{
    private static readonly Claim[] Own = [new("shift_schema", "2"), new("shift_purpose", "access")];

    public async ValueTask<IEnumerable<Claim>> GetClaimsAsync(TAccount account, long sessionID, CancellationToken cancellationToken)
    {
        if (host is null)
            return Own;

        var claims = (await host.GetClaimsAsync(account, sessionID, cancellationToken)).ToList();

        if (claims.FirstOrDefault(x => Own.Any(own => own.Type == x.Type)) is { } taken)
            throw new InvalidOperationException($"The claim '{taken.Type}' is the endpoints' own: the host's claims cannot set it.");

        return claims.Concat(Own);
    }
}
