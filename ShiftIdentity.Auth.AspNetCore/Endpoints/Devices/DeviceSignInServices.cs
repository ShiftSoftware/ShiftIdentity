using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.DeviceSignIn;
using ShiftSoftware.ShiftIdentity.Auth.Flows;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Devices;

/// <summary>The host's devices and the key of their codes. Registered only while device sign-in is on.</summary>
internal sealed record DeviceSignInServices(AuthDeviceSignInOptions Options, byte[] Key);

/// <summary>The answers of device sign-in, for both hosts of the endpoints.</summary>
internal static class DeviceAnswers
{
    public static DeviceAuthorizationStartedAnswer Of(AuthDeviceSignInStart start, AuthDeviceSignInOptions options) => new()
    {
        DeviceCode = start.DeviceCode,
        UserCode = start.UserCode,
        VerificationUri = options.VerificationUri,
        VerificationUriComplete = options.VerificationUri + "?code=" + start.UserCode,
        ExpiresIn = (int)options.Lifetime.TotalSeconds,
        Interval = options.Interval,
    };

    /// <param name="found">The code, with its row.</param>
    /// <param name="accountName">The account, only for the one who approved it.</param>
    public static DeviceAuthorizationAnswer Of<TRow>(AuthDeviceSignInLookup<TRow> found, string? accountName = null)
        where TRow : class, IAuthDeviceSignIn
    {
        var row = found.Row!;

        return new()
        {
            UserCode = found.UserCode,
            ClientDisplayName = found.ClientName,
            AccountName = accountName,
            State = row.State,
            CreatedAt = row.CreatedAt,
            ExpiresAt = row.ExpiresAt,
        };
    }
}
