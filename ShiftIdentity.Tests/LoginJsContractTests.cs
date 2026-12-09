using Xunit;

namespace ShiftIdentity.Tests;

/// <summary>Login JS's generated types, routes and wire samples are what the server's C# code produces now.</summary>
public sealed class LoginJsContractTests
{
    [Fact]
    public void Login_JS_s_generated_files_match_the_server()
    {
        var stale = GeneratedFiles.Stale(GeneratedFiles.For(LoginJsFolder()));
        Assert.True(stale.Count == 0, "Out of date, build clients/LoginJsGenerator to rewrite: " + string.Join(", ", stale));
    }

    private static string LoginJsFolder()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            var loginJs = Path.Combine(folder.FullName, "clients", "login-js");
            if (Directory.Exists(loginJs)) return loginJs;
        }
        throw new DirectoryNotFoundException("clients/login-js was not found above " + AppContext.BaseDirectory);
    }
}
