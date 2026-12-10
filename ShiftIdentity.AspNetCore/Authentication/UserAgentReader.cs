using System.Text.RegularExpressions;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;

/// <summary>
/// Names the browser and the operating system in a User-Agent, for the device list: enough for a person to recognize
/// their own devices, nothing more. Null when it knows neither; never a reason to refuse anything.
/// </summary>
internal static partial class UserAgentReader
{
    /// <summary>The browser (with its major version) and the operating system, each null when not recognized.</summary>
    internal static (string? Browser, string? OperatingSystem) Read(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
            return (null, null);

        return (Browser(userAgent), OperatingSystem(userAgent));
    }

    // The order matters: Edge, Opera and Samsung Internet also name Chrome and Safari, and Chrome names Safari.
    private static string? Browser(string userAgent)
    {
        (string Name, Regex Pattern)[] browsers =
        [
            ("Edge", EdgePattern()),
            ("Opera", OperaPattern()),
            ("Samsung Internet", SamsungPattern()),
            ("Firefox", FirefoxPattern()),
            ("Chrome", ChromePattern()),
            ("Safari", SafariPattern()),
        ];

        foreach (var (name, pattern) in browsers)
        {
            if (pattern.Match(userAgent) is { Success: true } match)
                return $"{name} {match.Groups[1].Value}";
        }

        // An app's own client (Dart, OkHttp, CFNetwork and the like) names itself first.
        return AppPattern().Match(userAgent) is { Success: true } app ? app.Groups[1].Value : null;
    }

    private static string? OperatingSystem(string userAgent)
    {
        if (userAgent.Contains("Windows", StringComparison.Ordinal))
            return "Windows";

        if (AndroidPattern().Match(userAgent) is { Success: true } android)
            return $"Android {android.Groups[1].Value}";

        if (IosPattern().Match(userAgent) is { Success: true } ios)
            return $"iOS {ios.Groups[1].Value}";

        if (userAgent.Contains("Mac OS X", StringComparison.Ordinal) || userAgent.Contains("Macintosh", StringComparison.Ordinal))
            return "macOS";

        if (userAgent.Contains("CrOS", StringComparison.Ordinal))
            return "ChromeOS";

        if (userAgent.Contains("Linux", StringComparison.Ordinal))
            return "Linux";

        return null;
    }

    [GeneratedRegex(@"\bEdgA?/(\d+)")]
    private static partial Regex EdgePattern();

    [GeneratedRegex(@"\bOPR/(\d+)")]
    private static partial Regex OperaPattern();

    [GeneratedRegex(@"\bSamsungBrowser/(\d+)")]
    private static partial Regex SamsungPattern();

    [GeneratedRegex(@"\b(?:Firefox|FxiOS)/(\d+)")]
    private static partial Regex FirefoxPattern();

    [GeneratedRegex(@"\b(?:Chrome|CriOS)/(\d+)")]
    private static partial Regex ChromePattern();

    [GeneratedRegex(@"\bVersion/(\d+)(?:\.\d+)*(?: Mobile/\w+)? Safari/")]
    private static partial Regex SafariPattern();

    [GeneratedRegex(@"^(?!Mozilla/)([A-Za-z][\w.\-]{0,40})/\d")]
    private static partial Regex AppPattern();

    [GeneratedRegex(@"\bAndroid (\d+)")]
    private static partial Regex AndroidPattern();

    [GeneratedRegex(@"\b(?:iPhone|iPad|iPod).*? OS (\d+)_")]
    private static partial Regex IosPattern();
}
