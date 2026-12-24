using ShiftIdentity.Auth.Sample.Data;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Localization;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftIdentity.Auth.Sample.Endpoints;

/// <summary>
/// <c>POST sessions/sign-out-all</c>: ends every session of the customer, this device's too. An endpoint of the sample's
/// own beside the ready-made ones, over the same services they use.
/// </summary>
public class SignOutEverywhere(AuthSessions<CustomerSession, Customer> sessions, ShiftAuthLocalizer localizer)
    : AuthEndpoint<AuthNoRequest, DevicesSignedOutAnswer>
{
    public override async Task<AuthEndpointResult<DevicesSignedOutAnswer>> HandleAsync(AuthNoRequest request, AuthEndpointContext context)
    {
        // An access token is good for some minutes after its session ended. One that was signed out may not act on the rest.
        if (context.User.AccountID() is not { } accountID
            || context.User.SessionID() is not { } sessionID
            || !await sessions.IsLiveAsync(accountID, sessionID, context.CancellationToken))
        {
            throw AuthFailure.Exception(400, AuthResultCode.SessionEnded, localizer["The session has ended. Sign in again."]);
        }

        var count = await sessions.RevokeAllAsync(accountID, SessionRevokeReason.SignedOutEverywhere, context.CancellationToken);

        return AuthEndpointResult<DevicesSignedOutAnswer>.Ok(new() { Count = count });
    }
}
