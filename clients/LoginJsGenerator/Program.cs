using System.Text;

// Usage: LoginJsGenerator [project folder] [--check]
// --check writes nothing and fails when a generated file differs from what the C# code produces.
var check = args.Contains("--check");
var projectArgument = args.FirstOrDefault(arg => arg != "--check");
var project = Path.GetFullPath(projectArgument ?? Directory.GetCurrentDirectory());
var loginJs = Path.Combine(project, "..", "login-js");

var generated = new Dictionary<string, string>
{
    [Path.Combine(loginJs, "src", "generated", "identity.ts")] = TypeScriptContract.Generate(),
    [Path.Combine(loginJs, "test", "fixtures", "wire.json")] = WireFixtures.Generate(),
};

if (check)
{
    var stale = generated.Where(file => !IsCurrent(file.Key, file.Value)).Select(file => Path.GetFullPath(file.Key)).ToList();
    foreach (var file in stale) Console.Error.WriteLine($"LoginJsGenerator: {file} is out of date. Build clients/LoginJsGenerator to rewrite it.");
    return stale.Count == 0 ? 0 : 1;
}

foreach (var (file, content) in generated)
{
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    File.WriteAllText(file, content, new UTF8Encoding(false));
    Console.WriteLine($"LoginJsGenerator: wrote {Path.GetFullPath(file)}");
}
return 0;

static bool IsCurrent(string file, string content) => File.Exists(file) && File.ReadAllText(file).ReplaceLineEndings("\n") == content;
