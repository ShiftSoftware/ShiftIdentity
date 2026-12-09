using System.Text;

// Usage: LoginJsGenerator [project folder]. ShiftIdentity.Tests fails when the files it writes are out of date.
var project = Path.GetFullPath(args.FirstOrDefault() ?? Directory.GetCurrentDirectory());
var files = GeneratedFiles.For(Path.Combine(project, "..", "login-js"));

foreach (var file in GeneratedFiles.Stale(files))
{
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    File.WriteAllText(file, files[file], new UTF8Encoding(false));
    Console.WriteLine($"LoginJsGenerator: wrote {Path.GetFullPath(file)}");
}
