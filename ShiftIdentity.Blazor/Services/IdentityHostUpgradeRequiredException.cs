using System.Reflection;

namespace ShiftSoftware.ShiftIdentity.Blazor.Services;

/// <summary>
/// The Identity host answered 404 Not Found at a v2 sign-in address. Either the host runs an older ShiftIdentity
/// release that does not have the address, or its authority is off. The app stops with this error. It does not retry
/// quietly, and it does not sign the user out.
/// </summary>
public sealed class IdentityHostUpgradeRequiredException : InvalidOperationException
{
    private IdentityHostUpgradeRequiredException(Uri address, string requiredRelease)
        : base(Describe(address, requiredRelease))
    {
        Address = address;
        RequiredRelease = requiredRelease;
    }

    /// <summary>The address that answered 404 Not Found.</summary>
    public Uri Address { get; }

    /// <summary>The ShiftIdentity release of this app. An Identity host on this release or a later one has the address.</summary>
    public string RequiredRelease { get; }

    internal static IdentityHostUpgradeRequiredException At(HttpClient http, string route)
    {
        var address = http.BaseAddress is { } root
            ? new Uri(root, route)
            : new Uri(route, UriKind.RelativeOrAbsolute);

        return new IdentityHostUpgradeRequiredException(address, ReleaseOfThisPackage());
    }

    private static string Describe(Uri address, string release) =>
        $"The Identity host answered 404 Not Found at {address}. This app signs in through that address. " +
        $"An Identity host has it only when it runs a ShiftIdentity release with the v2 sign-in addresses and its " +
        $"authority is on (ShiftIdentityConfiguration.Authority.Enabled). Upgrade the Identity host to ShiftIdentity " +
        $"{release} (the release of this app) or later, turn its authority on, and deploy it before this app.";

    private static string ReleaseOfThisPackage()
    {
        var assembly = typeof(IdentityHostUpgradeRequiredException).Assembly;

        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString()
            ?? "unknown";

        // The informational version can end with "+<commit>". The release is the part before it.
        var metadata = version.IndexOf('+');

        return metadata < 0 ? version : version[..metadata];
    }
}
