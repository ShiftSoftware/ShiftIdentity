using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

/// <summary>
/// The password typed on the phone to let a screen sign in. The phone never signs in, so the user's last sign-in and the
/// direct issuer's counter stay as they are, and the audit names the screen's request.
/// </summary>
internal sealed class IdentityDevicePasswordFlow(
    IdentityAdmissionServices services,
    DateTimeOffset startedAt,
    Guid deviceID,
    Func<IdentitySecurityTransaction, DateTimeOffset, DateTimeOffset, Task<AuthOutcome>> proceed)
    : IdentityPasswordFlow(services, startedAt, deviceID, proceed)
{
    // The count of wrong proofs is cleared once the screen is approved, not by the password.
    protected override bool IsComplete(User account, IAuthSecurityState state) => false;
}
