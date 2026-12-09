using System.Text;

// Usage: LoginJsGenerator [project folder] [--check]
// --check writes nothing and fails when a generated file differs from what the C# code produces.
var check = args.Contains("--check");
var projectArgument = args.FirstOrDefault(arg => arg != "--check");
var project = Path.GetFullPath(projectArgument ?? Directory.GetCurrentDirectory());
var loginJs = Path.Combine(project, "..", "login-js");

var files = GeneratedFiles.For(loginJs);
var stale = GeneratedFiles.Stale(files);

if (check)
{
    foreach (var file in stale) Console.Error.WriteLine($"LoginJsGenerator: {Path.GetFullPath(file)} is out of date. Build clients/LoginJsGenerator to rewrite it.");
    return stale.Count == 0 ? 0 : 1;
}

foreach (var file in stale)
{
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    File.WriteAllText(file, files[file], new UTF8Encoding(false));
    Console.WriteLine($"LoginJsGenerator: wrote {Path.GetFullPath(file)}");
}
return 0;
