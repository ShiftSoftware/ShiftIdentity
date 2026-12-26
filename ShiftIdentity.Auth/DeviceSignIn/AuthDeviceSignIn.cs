namespace ShiftSoftware.ShiftIdentity.Auth.DeviceSignIn;

/// <summary>
/// One device sign-in, in the package's table (<see cref="AuthDeviceSignInModel.ConfigureAuthDeviceSignIns{TAccount}"/>). A host
/// that has a table of its own implements <see cref="IAuthDeviceSignIn"/> on its row instead.
/// </summary>
public sealed class AuthDeviceSignIn : IAuthDeviceSignIn
{
    public Guid ID { get; set; }

    public byte[]? DeviceCodeDigest { get; set; }

    public byte[]? UserCodeDigest { get; set; }

    public string ClientID { get; set; } = "";

    public AuthDeviceSignInState State { get; set; }

    public long? AccountID { get; set; }

    public long? SecurityVersion { get; set; }

    public long? FactorGeneration { get; set; }

    public DateTimeOffset? AuthenticatedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? ApprovedAt { get; set; }

    public DateTimeOffset? LastPolledAt { get; set; }

    public int Interval { get; set; }

    /// <summary>Changes with every save, so of two changes at once the later one fails.</summary>
    public byte[] RowVersion { get; set; } = [];
}
