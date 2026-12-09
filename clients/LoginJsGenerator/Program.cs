using System.Diagnostics;
using System.Text;

var project = Path.GetFullPath(args.FirstOrDefault() ?? Directory.GetCurrentDirectory());
var loginJs = Path.GetFullPath(Path.Combine(project, "..", "login-js"));
var files = new Dictionary<string, string>
{
    [Path.Combine(loginJs, "src", "generated", "identity.ts")] = TypeScriptContract.Generate(),
    [Path.Combine(loginJs, "test", "fixtures", "wire.json")] = WireFixtures.Generate(),
};
var stale = files.Keys
    .Where(file => !File.Exists(file) || File.ReadAllText(file).ReplaceLineEndings("\n") != files[file])
    .ToList();

foreach (var file in stale)
{
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    File.WriteAllText(file, files[file], new UTF8Encoding(false));
    Console.WriteLine($"LoginJsGenerator: wrote {file}");
}

if (stale.Count == 0)
    return 0;

Console.WriteLine("LoginJsGenerator: the generated files changed, running Login JS's tests");

if (!Directory.Exists(Path.Combine(loginJs, "node_modules")) && Npm("ci") != 0)
    return 1;

return Npm("test");

int Npm(string arguments)
{
    var npm = OperatingSystem.IsWindows()
        ? new ProcessStartInfo("cmd.exe", $"/c npm {arguments}")
        : new ProcessStartInfo("npm", arguments);
    npm.WorkingDirectory = loginJs;
    using var process = Process.Start(npm)!;
    process.WaitForExit();
    return process.ExitCode;
}
