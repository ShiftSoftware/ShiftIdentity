// The files the generator keeps in Login JS, and what each should hold. ShiftIdentity.Tests compiles this file too, so
// that a server change that leaves them out of date fails the server's tests.
static class GeneratedFiles
{
    public static Dictionary<string, string> For(string loginJs) => new()
    {
        [Path.Combine(loginJs, "src", "generated", "identity.ts")] = TypeScriptContract.Generate(),
        [Path.Combine(loginJs, "test", "fixtures", "wire.json")] = WireFixtures.Generate(),
    };

    public static List<string> Stale(Dictionary<string, string> files) =>
        files.Where(file => !File.Exists(file.Key) || File.ReadAllText(file.Key).ReplaceLineEndings("\n") != file.Value)
            .Select(file => file.Key)
            .ToList();
}
