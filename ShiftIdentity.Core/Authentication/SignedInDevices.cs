using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace ShiftSoftware.ShiftIdentity.Core.Authentication;

/// <summary>
/// The devices an account is signed in on, the most recently used first; none while refresh tokens are not rotated, when
/// no device is stored. A read for the account screens: it proves and issues nothing.
/// </summary>
public sealed record SignedInDevicesRead(IReadOnlyList<SignedInDeviceView> Devices) : AuthOutcome;

/// <summary>
/// One signed-in device. <see cref="App"/> is the app or client it signed in to; <see cref="Provider"/> how it signed in
/// (none: the password); <see cref="Browser"/> and <see cref="OperatingSystem"/> are read from its User-Agent and are
/// null when it sent none the reader knows. <see cref="Current"/> marks the device asking.
/// </summary>
public sealed record SignedInDeviceView(
    long ID,
    string App,
    SignInProvider? Provider,
    string? Browser,
    string? OperatingSystem,
    DateTimeOffset SignedInAt,
    DateTimeOffset LastSeenAt,
    bool Current);

/// <summary>How many devices a sign-out ended.</summary>
public sealed record DevicesSignedOut(int Count) : AuthOutcome;

/// <summary>Signs out one of the signed-in account's own devices.</summary>
public sealed record SignOutDeviceRequest(
    [property: Range(1, long.MaxValue)] long SessionID);

/// <summary>
/// Signs out every other device of the signed-in account and gives this one a new session. <see cref="RefreshToken"/> is
/// this device's own, of the same session as the access token: an access token alone gets no new session.
/// </summary>
public sealed record SignOutOtherDevicesRequest(
    [property: Required, MaxLength(16384)] string RefreshToken);

/// <summary>Ends the device that holds this refresh token. It needs no access token, so it works after one expired.</summary>
public sealed record LogOutRequest(
    [property: Required, MaxLength(16384)] string RefreshToken);

/// <summary>
/// An administrator signs out one device of a user. The user is named by its numeric ID or by the encoded key a dashboard
/// form holds, not both.
/// </summary>
public sealed record AdminSignOutDeviceRequest(
    long UserID,
    [property: Range(1, long.MaxValue)] long SessionID,
    string? UserKey = null);

/// <summary>
/// An administrator signs a user out everywhere: every device ends and the user's security version is raised, so no
/// token issued before works past its expiry. The user is named by its numeric ID or by its encoded key, not both.
/// </summary>
public sealed record AdminSignOutEverywhereRequest(
    long UserID,
    string? UserKey = null);
