using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;

/// <summary>
/// ShiftIdentity's authenticator steps on the package's <see cref="AuthAuthenticator"/>: the policy comes from the locked
/// policy row, the account name is the username, and a pending secret is bound to its operation.
/// </summary>
internal static class MfaMaterial
{
    /// <summary>The name an authenticator app shows; stored in every app that holds a ShiftIdentity secret.</summary>
    internal const string Issuer = "Shift Identity";

    internal static NewAuthenticatorSetup Prepare(
        IdentityAdmissionServices services,
        IdentitySecurityTransaction unit,
        AuthenticationOperation op)
    {
        var setup = services.Authenticator.Prepare(unit.User.Username, PendingPurpose(op), Policy(unit));

        op.ProtectedPendingTotpSecret = setup.ProtectedSecret;

        return new(
            setup.ManualKey,
            setup.Uri,
            setup.QrCodeSvg);
    }

    internal static byte[] ReadPending(IdentityAdmissionServices services, AuthenticationOperation op) =>
        services.Authenticator.ReadPending(op.ProtectedPendingTotpSecret, PendingPurpose(op));

    internal static byte[] ReadActive(IdentityAdmissionServices services, UserSecurityState security) =>
        services.Authenticator.ReadActive(security);

    internal static byte[] ReadActive(IdentityMaterialProtector protector, UserSecurityState security) =>
        Authenticator(protector).ReadActive(security);

    internal static void ProtectActive(IdentityMaterialProtector protector, UserSecurityState security, byte[] secret) =>
        Authenticator(protector).ProtectActive(security, secret);

    internal static AuthTotpPolicy Policy(IdentitySecurityTransaction unit) => new(
        unit.Policy.TotpDigits,
        unit.Policy.TotpPeriodSeconds,
        unit.Policy.TotpWindowPast,
        unit.Policy.TotpWindowFuture);

    internal static AuthAuthenticator Authenticator(IdentityMaterialProtector protector) => new(protector.Material, Issuer);

    private static string PendingPurpose(AuthenticationOperation op) => FormattableString.Invariant(
        $"Pending.v1:{op.ID:N}:{op.UserID}:{op.SecurityVersion}:{op.FactorGeneration}:{op.PolicyRevision}:{(int)op.Purpose}");
}
