using System.ComponentModel.DataAnnotations;
using ShiftSoftware.ShiftEntity.Model.Validation;

namespace ShiftSoftware.ShiftIdentity.Auth.Contracts;

// The requests and responses of the signed-in account's devices: the list, signing one out, signing out the others.

/// <summary>
/// One signed-in device. A host derives from it to add its own fields, which are filled from its session entity by name.
/// </summary>
public record SessionView
{
    /// <summary>The session's ID, to sign it out with.</summary>
    public string ID { get; set; } = "";

    /// <summary>Whether this is the device asking.</summary>
    public bool Current { get; set; }

    /// <summary>The device's own ID, when its app sent one.</summary>
    public string? DeviceID { get; set; }

    public DateTimeOffset SignedInAt { get; set; }

    /// <summary>When the device last signed in or refreshed its tokens.</summary>
    public DateTimeOffset LastSeenAt { get; set; }
}

/// <summary>Signs out one device of the signed-in account.</summary>
public record SignOutSessionRequest : IShiftEntityValidatable
{
    /// <summary>The session, as <see cref="SessionView.ID"/> has it.</summary>
    [Required]
    [MaxLength(128)]
    public string ID { get; init; } = "";
}

/// <summary>Signs out every other device of the account.</summary>
public record SignOutOthersRequest : IShiftEntityValidatable
{
    /// <summary>
    /// This device's refresh token. It is replaced, so a copy of it is signed out too; an access token alone, which a thief
    /// may hold, signs nobody out.
    /// </summary>
    [Required]
    [MaxLength(4096)]
    public string RefreshToken { get; init; } = "";
}
