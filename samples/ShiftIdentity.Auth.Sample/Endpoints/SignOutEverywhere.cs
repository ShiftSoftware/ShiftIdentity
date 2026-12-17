using ShiftIdentity.Auth.Sample.Data;
using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;
using System.Security.Claims;

namespace ShiftIdentity.Auth.Sample.Endpoints;

/// <summary>
/// An endpoint of the sample's own beside the ready-made ones: ordinary minimal API, over the same services they use.
/// </summary>
public static class SignOutEverywhere
{
    /// <summary><c>POST sessions/sign-out-all</c>: ends every session of the customer, this device's too.</summary>
    public static void MapSignOutEverywhere(this RouteGroupBuilder auth)
    {
        auth.MapPost("sessions/sign-out-all", HandleAsync)
            .RequireAuthorization()
            .Produces<ShiftEntityResponse<AuthNoResponse>>();
    }

    private static async Task<IResult> HandleAsync(
        ClaimsPrincipal user,
        AuthSessions<CustomerSession, Customer> sessions,
        CancellationToken cancellationToken)
    {
        // An access token is good for some minutes after its session ended. One that was signed out may not act on the rest.
        if (user.AccountID() is not { } accountID
            || user.SessionID() is not { } sessionID
            || !await sessions.IsLiveAsync(accountID, sessionID, cancellationToken))
        {
            return Results.Unauthorized();
        }

        await sessions.RevokeAllAsync(accountID, SessionRevokeReason.SignedOutEverywhere, cancellationToken);

        return Results.Ok(new ShiftEntityResponse<AuthNoResponse>());
    }
}
