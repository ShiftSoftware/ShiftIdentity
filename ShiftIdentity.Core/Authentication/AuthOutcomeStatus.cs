namespace ShiftSoftware.ShiftIdentity.Core.Authentication;

/// <summary>The HTTP status the api/identity/v2 routes answer an outcome with.</summary>
public static class AuthOutcomeStatus
{
    public static int Of(AuthOutcome outcome) => outcome switch
    {
        AuthenticationRefused { Code: AuthenticationFailure.Unavailable } => 503,
        AuthenticationRefused { Code: AuthenticationFailure.StaleOperation } => 409,
        AuthenticationRefused { Code: AuthenticationFailure.ReauthenticationRequired } => 403,
        AuthenticationRefused => 400,
        SecurityDeliveryRequested => 202,
        _ => 200
    };
}
