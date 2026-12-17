using System.Globalization;
using System.Security.Claims;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore;

/// <summary>Reads the package's own claims from a signed-in caller, for a host's endpoints beside the ready-made ones.</summary>
public static class ShiftAuthPrincipalExtensions
{
    /// <summary>The ID of the signed-in account, or null when the caller has none.</summary>
    public static long? AccountID(this ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);

        return Read(principal, ClaimTypes.NameIdentifier) ?? Read(principal, "sub");
    }

    /// <summary>The ID of the caller's session, or null when the caller has none.</summary>
    public static long? SessionID(this ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);

        return Read(principal, "sid") ?? Read(principal, ClaimTypes.Sid);
    }

    private static long? Read(ClaimsPrincipal principal, string type)
    {
        var value = principal.FindFirst(type)?.Value;

        return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            ? id
            : null;
    }
}
