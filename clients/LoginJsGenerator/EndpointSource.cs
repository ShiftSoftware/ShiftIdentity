using System.Text.RegularExpressions;
using ShiftSoftware.ShiftIdentity.Core.Authentication;

// Reads the routes and status codes the server maps from its endpoint sources, the way the JavaScript and Dart token
// clients' tests read them, so that the server keeps its route strings and Login JS still takes them from there.
sealed class EndpointSource
{
    const string Endpoints = "ShiftIdentity.AspNetCore/Endpoints/";

    public string V2Base { get; }
    public List<(string Name, string Route)> V2Routes { get; } = [];
    public List<(string Name, string Route)> AuthRoutes { get; } = [];
    readonly List<(string Type, string? Property, string? Value, int Status)> statuses = [];

    public EndpointSource(string repository)
    {
        var admission = Read(repository, "AdmissionEndpoints.cs");
        V2Base = Single(admission, @"\.MapGroup\(""/([^""]+)""\)", "the v2 route group");
        foreach (var file in new[] { admission, Read(repository, "DeviceAuthorizationEndpoints.cs") })
            foreach (Match match in Regex.Matches(file, @"\bgroup\.Map(?:Get|Post|Put|Delete)\(""/([^""]+)"""))
                Add(V2Routes, match.Groups[1].Value);
        foreach (Match match in Regex.Matches(Read(repository, "AuthEndpoints.cs"), @"\bapp\.Map(?:Get|Post)\(""(api/Auth/[^""]+)"""))
            Add(AuthRoutes, match.Groups[1].Value, match.Groups[1].Value["api/Auth/".Length..]);

        var result = Single(admission, @"static IResult Result\(AuthOutcome \w+\)[^{]*\{(.*?)\}\);", "AdmissionEndpoints.Result");
        foreach (Match arm in Regex.Matches(result, @"(\w+)(?:\s*\{\s*(\w+):\s*\w+\.(\w+)\s*\})?\s*=>\s*(\d{3})"))
            statuses.Add((arm.Groups[1].Value, arm.Groups[2].Success ? arm.Groups[2].Value : null, arm.Groups[3].Success ? arm.Groups[3].Value : null,
                int.Parse(arm.Groups[4].Value)));
        if (V2Routes.Count == 0 || AuthRoutes.Count == 0 || !statuses.Any(arm => arm.Type == "_"))
            throw new InvalidOperationException("LoginJsGenerator no longer recognizes the routes or status codes in " + Endpoints + ".");
    }

    public int StatusOf(AuthOutcome outcome) => statuses.First(arm =>
        arm.Type == "_" || arm.Type == outcome.GetType().Name &&
        (arm.Property is null || outcome.GetType().GetProperty(arm.Property)?.GetValue(outcome)?.ToString() == arm.Value)).Status;

    static void Add(List<(string Name, string Route)> routes, string route, string? path = null)
    {
        var segments = (path ?? route).Split('/');
        var name = Camel(segments.Where(segment => !segment.StartsWith('{')));
        if (routes.Any(existing => existing.Name == name))
            name += "By" + Camel(segments.Where(segment => segment.StartsWith('{')).Select(segment => segment.Trim('{', '}').Split(':')[0]), upper: true);
        routes.Add((name, route));
    }

    static string Camel(IEnumerable<string> segments, bool upper = false) => string.Concat(segments
        .SelectMany(segment => segment.Split('-'))
        .Select((word, index) => index == 0 && !upper ? char.ToLowerInvariant(word[0]) + word[1..] : char.ToUpperInvariant(word[0]) + word[1..]));

    static string Read(string repository, string file) => File.ReadAllText(Path.Combine(repository, Endpoints, file));

    static string Single(string source, string pattern, string what) =>
        Regex.Match(source, pattern, RegexOptions.Singleline) is { Success: true } match
            ? match.Groups[1].Value
            : throw new InvalidOperationException("LoginJsGenerator could not find " + what + " in " + Endpoints + ".");
}
