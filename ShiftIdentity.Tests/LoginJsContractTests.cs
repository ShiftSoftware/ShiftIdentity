using System.Reflection;
using Xunit;

namespace ShiftIdentity.Tests;

public class LoginJsContractTests
{
    private static readonly string LoginJs = typeof(LoginJsContractTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(x => x.Key == "LoginJsDirectory").Value!;

    [Fact]
    public void TheCommittedTypeScriptContractIsCurrent() =>
        Assert.Equal(Committed("src/generated/identity.ts"), TypeScriptContract.Generate());

    [Fact]
    public void TheCommittedWireFixturesAreCurrent() =>
        Assert.Equal(Committed("test/fixtures/wire.json"), WireFixtures.Generate());

    // Build clients/LoginJsGenerator to rewrite both files after a wire type changes.
    private static string Committed(string file) => File.ReadAllText(Path.Combine(LoginJs, file)).ReplaceLineEndings("\n");
}
