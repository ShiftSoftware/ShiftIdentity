using System;
using System.Linq;

namespace ShiftSoftware.ShiftIdentity.Core;

/// <summary>
/// The auth pages (sign-in, consent, device sign-in, reset and verify links) are one static HTML page shipped in ShiftIdentity.Dashboard.Blazor's static web assets. A host
/// serves it at the <see cref="Routes"/> by rewriting them to <see cref="File"/>, so no Blazor loads before the form.
/// </summary>
public static class StaticAuthPages
{
    public const string File = "/_content/ShiftSoftware.ShiftIdentity.Dashboard.Blazor/auth/index.html";

    public static readonly string[] Routes =
    [
        "Identity/login",
        "Identity/Auth/AuthCode",
        "Identity/device",
        "Identity/ResetPassword",
        "Identity/VerifyEmail",
        "Identity/SendResetPasswordLink",
        "Identity/SendEmailVerificationLink"
    ];

    /// <summary>Whether <paramref name="path"/> (with or without its leading slash) is one of the <see cref="Routes"/>, or below one.</summary>
    public static bool Serves(string? path)
    {
        var value = (path ?? "").Trim('/');
        return Routes.Any(route => value.Equals(route, StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith(route + "/", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The static page's own address for an auth route, for a host that does not rewrite the routes. The page reads
    /// which screen to show from <c>screen</c>; the query and fragment are kept.
    /// </summary>
    public static string Address(string route, string query, string fragment)
    {
        var rest = query.TrimStart('?');
        return File + "?screen=" + Uri.EscapeDataString(route.Trim('/')) + (rest.Length > 0 ? "&" + rest : "") + fragment;
    }
}
