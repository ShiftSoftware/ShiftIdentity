using ShiftSoftware.ShiftEntity.Model.Validation;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace ShiftSoftware.ShiftIdentity.Auth.Contracts;

// The requests and answers of the signed-in account's devices: the list, signing one out, signing out the others.

/// <summary>The devices the account is signed in on, the most recently used first: <c>signedInDevices</c>.</summary>
/// <typeparam name="TView">One device: the package's, or the host's with its own fields.</typeparam>
public record DevicesAnswer<TView> : AuthAnswer
    where TView : SessionView
{
    /// <inheritdoc/>
    protected override string GetKind() => "signedInDevices";

    public IReadOnlyList<TView> Devices { get; set; } = [];
}

/// <summary>How many devices a sign-out ended: <c>devicesSignedOut</c>.</summary>
public record DevicesSignedOutAnswer : AuthAnswer
{
    /// <inheritdoc/>
    protected override string GetKind() => "devicesSignedOut";

    public int Count { get; set; }
}

/// <summary>
/// One signed-in device. A host derives from it to add its own fields, which are filled from its session entity by name, and
/// sets the ones the package does not know: the app, the provider, the browser and the operating system.
/// </summary>
public record SessionView
{
    /// <summary>The session's ID, to sign it out with.</summary>
    public long ID { get; set; }

    /// <summary>The app it signed in to.</summary>
    public string App { get; set; } = "";

    /// <summary>The provider it signed in with; null for a password, a code, or when it is not known.</summary>
    public int? Provider { get; set; }

    public string? Browser { get; set; }

    public string? OperatingSystem { get; set; }

    public DateTimeOffset SignedInAt { get; set; }

    /// <summary>When the device last signed in or refreshed its tokens.</summary>
    public DateTimeOffset LastSeenAt { get; set; }

    /// <summary>Whether this is the device asking.</summary>
    public bool Current { get; set; }

    /// <summary>The device's own ID; left out when its app sent none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DeviceID { get; set; }
}

/// <summary>Signs out one device of the signed-in account.</summary>
public record SignOutDeviceRequest : IShiftEntityValidatable
{
    /// <summary>The session, as <see cref="SessionView.ID"/> has it.</summary>
    [Range(1, long.MaxValue)]
    public long SessionID { get; init; }
}

/// <summary>Signs out every other device of the account.</summary>
public record SignOutOtherDevicesRequest : IShiftEntityValidatable
{
    /// <summary>
    /// This device's refresh token, of the same session as its access token. It is replaced, so a copy of it is signed out
    /// too; an access token alone, which a thief may hold, signs nobody out.
    /// </summary>
    [Required]
    [MaxLength(16384)]
    public string RefreshToken { get; init; } = "";
}
