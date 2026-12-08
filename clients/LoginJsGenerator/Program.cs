using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

var check = args.Contains("--check");
args = args.Where(arg => arg != "--check").ToArray();
var project = Path.GetFullPath(args.Length > 0 ? args[0] : Directory.GetCurrentDirectory());
var loginJs = Path.Combine(project, "..", "login-js");
var page = args.Length > 1 ? args[1] : Path.Combine(project, "..", "..", "ShiftIdentity.Dashboard.Blazor", "wwwroot", "auth", "index.html");
var resources = args.Length > 2 ? args[2] : Path.Combine(project, "..", "..", "..", "ShiftFrameworkLocalization", "ShiftSoftwareLocalization", "Identity");
var source = Path.Combine(loginJs, "src", "auth-pages");
var endpoints = new EndpointSource(Path.Combine(project, "..", ".."));
var contract = new Dictionary<string, string>
{
    [Path.Combine(loginJs, "src", "generated", "identity.ts")] = TypeScriptContract.Generate(endpoints),
    [Path.Combine(loginJs, "test", "fixtures", "wire.json")] = WireFixtures.Generate(endpoints),
};
if (check)
{
    var stale = contract.Where(file => !File.Exists(file.Key) || File.ReadAllText(file.Key).ReplaceLineEndings("\n") != file.Value).Select(file => file.Key).ToList();
    foreach (var file in stale) Console.Error.WriteLine($"LoginJsGenerator: {Path.GetFullPath(file)} is out of date. Build clients/LoginJsGenerator to rewrite it.");
    Environment.Exit(stale.Count == 0 ? 0 : 1);
}
foreach (var (file, content) in contract) WriteGenerated(file, content);

if (!File.Exists(page) || !Directory.Exists(resources))
{
    Console.WriteLine($"LoginJsGenerator: skipped, it needs {Path.GetFullPath(page)} and {Path.GetFullPath(resources)}.");
    return;
}

var languages = new Dictionary<string, string> { ["ar"] = "Resource.ar-IQ.resx", ["ku"] = "Resource.ku.resx", ["ru"] = "Resource.ru.resx" };

// Texts the page shows that the Identity resources do not have yet.
var pageOnly = new Dictionary<string, Dictionary<string, string>>
{
    ["Use another account"] = new() { ["ar"] = "استخدام حساب آخر", ["ku"] = "هەژمارێکی تر بەکاربهێنە", ["ru"] = "Использовать другую учётную запись" },
    ["Signed in as {0}"] = new() { ["ar"] = "تم تسجيل الدخول باسم {0}", ["ku"] = "چوویتە ژوورەوە وەک {0}", ["ru"] = "Вы вошли как {0}" },
};

var texts = new HashSet<string>(StringComparer.Ordinal) { "Login", "Show", "Hide" };
foreach (Match match in Regex.Matches(File.ReadAllText(page), "data-(?:t|label)=\"([^\"]+)\""))
    texts.Add(System.Net.WebUtility.HtmlDecode(match.Groups[1].Value));

var quoted = new Regex(@"'((?:[^'\\\n]|\\.)*)'|""((?:[^""\\\n]|\\.)*)""");
var sentence = new Regex("^[A-Z{].*[a-z]");
foreach (var file in Directory.GetFiles(source, "*.ts"))
    foreach (Match match in quoted.Matches(File.ReadAllText(file)))
    {
        var value = (match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value).Replace("\\'", "'");
        if (sentence.IsMatch(value) && value.Contains(' ')) texts.Add(value);
    }

var sorted = texts.Order(StringComparer.Ordinal).ToList();
Directory.CreateDirectory(Path.Combine(source, "i18n"));
foreach (var (code, file) in languages)
{
    var translated = ReadResx(Path.Combine(resources, file));
    var entries = new List<string>();
    foreach (var text in sorted)
    {
        var value = pageOnly.TryGetValue(text, out var own) && own.TryGetValue(code, out var ownValue) ? ownValue : translated.GetValueOrDefault(text);
        if (!string.IsNullOrEmpty(value) && value != text) entries.Add($"  {Json(text)}: {Json(value)}");
    }
    var body = "const strings: Record<string, string> = " + (entries.Count == 0 ? "{}" : "{\n" + string.Join(",\n", entries) + "\n}") + ";\n\nexport default strings;\n";
    File.WriteAllText(Path.Combine(source, "i18n", code + ".ts"), body, new UTF8Encoding(false));
    Console.WriteLine($"{code} {entries.Count} of {texts.Count}");
}

var english = ReadResx(Path.Combine(resources, "Resource.resx"));
var missing = sorted.Where(text => !english.ContainsKey(text) && !pageOnly.ContainsKey(text)).ToList();
if (missing.Count > 0) Console.WriteLine("Not in the resources yet (shown in English):\n" + string.Join("\n", missing.Select(text => "  " + text)));

static Dictionary<string, string> ReadResx(string file)
{
    var entries = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var data in XDocument.Load(file).Root!.Elements("data"))
        if (data.Attribute("name") is { } name && data.Element("value") is { } value) entries[name.Value] = value.Value;
    return entries;
}

static string Json(string text)
{
    var builder = new StringBuilder("\"");
    foreach (var c in text)
        builder.Append(c switch
        {
            '"' => "\\\"",
            '\\' => "\\\\",
            '\n' => "\\n",
            '\r' => "\\r",
            '\t' => "\\t",
            '\b' => "\\b",
            '\f' => "\\f",
            < ' ' => $"\\u{(int)c:x4}",
            _ => c.ToString(),
        });
    return builder.Append('"').ToString();
}

static void WriteGenerated(string file, string content)
{
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    File.WriteAllText(file, content, new UTF8Encoding(false));
    Console.WriteLine($"LoginJsGenerator: wrote {Path.GetFullPath(file)}");
}
