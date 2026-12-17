using Microsoft.AspNetCore.Components;

namespace ShiftIdentity.Auth.Sample.Web.Components;

/// <summary>The sign-in page's address, with the page to open after it.</summary>
public static class SignInAddress
{
    public const string ReturnTo = "returnTo";

    /// <summary>Signs in, then comes back to the page that is open now.</summary>
    public static string For(NavigationManager navigation)
    {
        var page = navigation.ToBaseRelativePath(navigation.Uri);

        return page.Length == 0 ? "sign-in" : $"sign-in?{ReturnTo}={Uri.EscapeDataString(page)}";
    }

    /// <summary>The page to open after the sign-in. A link can carry any address, so one outside this app is not followed.</summary>
    public static string After(NavigationManager navigation, string? returnTo)
    {
        return Uri.TryCreate(new Uri(navigation.BaseUri), returnTo, out var page)
            && page.AbsoluteUri.StartsWith(navigation.BaseUri, StringComparison.Ordinal)
            ? page.AbsoluteUri
            : navigation.BaseUri;
    }
}
