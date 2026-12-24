using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OtpNet;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Data;
using Xunit;

namespace ShiftIdentity.Tests.Sqlite;

/// <summary>
/// What the <c>api/identity/v2</c> routes answer, compared with the record in <c>v2-wire.txt</c>: every route with its
/// method and authorization, the answer to requests that are empty, wrong or not signed in, and the answers of a sign-in
/// and what follows it. The dashboard and Login JS depend on these answers, on hosts of different versions.
/// </summary>
/// <remarks>
/// A new route or a new kind of answer changes the record on purpose: the test writes what it got to
/// <c>v2-wire.actual.txt</c> beside the test's binaries, to compare and to copy over the record.
/// </remarks>
[Trait("Category", "Http")]
public sealed partial class V2WireRecordTests(SqliteIdentityFixture fixture) : IClassFixture<SqliteIdentityFixture>, IAsyncLifetime
{
    private const string AdminName = "wire-admin";
    private const string Base = "api/identity/v2/";

    private static readonly string[] Headers = ["Cache-Control", "Referrer-Policy", "WWW-Authenticate", "Location", "Allow"];

    private readonly StringBuilder record = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        // A clock that stands still, so no window of a request limit ends while the test runs.
        fixture.Clock = new ControlledClock(DateTimeOffset.UtcNow);

        await fixture.ResetAsync();

        await using var db = fixture.CreateContext();

        if (!await db.Users.AnyAsync(x => x.Username == AdminName, Ct))
            await fixture.CreateSyntheticUserAsync(AdminName, FullAccessTree.BuildJson([typeof(ShiftIdentityActions)]));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task The_routes_answer_as_recorded()
    {
        using var host = new ConfiguredIdentityHttpHost<IdentityTestDbContext>(fixture, s => s.Authority.RotateRefreshTokens = true);

        var routes = RoutesOf(host);

        await RecordRefusalsAsync(host, routes);
        await RecordSignInAsync(host);

        var expected = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Sqlite", "v2-wire.txt"), Ct);
        var actual = record.ToString().ReplaceLineEndings("\n");

        await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Sqlite", "v2-wire.actual.txt"), actual, Ct);

        Assert.Equal(expected.ReplaceLineEndings("\n"), actual);
    }

    private List<(string Method, string Path)> RoutesOf(ConfiguredIdentityHttpHost<IdentityTestDbContext> host)
    {
        var endpoints = host.Services.GetRequiredService<IEnumerable<EndpointDataSource>>()
            .SelectMany(x => x.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(x => x.RoutePattern.RawText!.TrimStart('/').StartsWith(Base, StringComparison.Ordinal))
            .Select(x => (Endpoint: x, Method: Assert.Single(x.Metadata.GetRequiredMetadata<HttpMethodMetadata>().HttpMethods)))
            .OrderBy(x => x.Endpoint.RoutePattern.RawText, StringComparer.Ordinal)
            .ThenBy(x => x.Method, StringComparer.Ordinal)
            .ToList();

        record.Append("ROUTES\n\n");

        foreach (var (endpoint, method) in endpoints)
        {
            var policies = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(x => x.Policy ?? "signed in");
            var accepts = endpoint.Metadata.GetMetadata<IAcceptsMetadata>();
            var anonymous = endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;

            record.Append($"{method} {endpoint.RoutePattern.RawText!.TrimStart('/')}");
            record.Append($" | policy: {string.Join(", ", policies)}{(anonymous ? "anonymous" : "")}");
            record.Append($" | body: {accepts?.RequestType?.Name}{(accepts?.IsOptional == true ? " (optional)" : "")}\n");
        }

        return [.. endpoints.Select(x => (x.Method, PathOf(x.Endpoint.RoutePattern.RawText!)))];
    }

    private static string PathOf(string pattern)
    {
        var path = pattern.TrimStart('/');

        path = ProviderParameter().Replace(path, "microsoft");

        return path.Replace("{userKey}", "someone").Replace("{userCode}", "ABCD-EFGH");
    }

    [GeneratedRegex(@"\{provider.*?\)\}")]
    private static partial Regex ProviderParameter();

    private async Task RecordRefusalsAsync(ConfiguredIdentityHttpHost<IdentityTestDbContext> host, List<(string Method, string Path)> routes)
    {
        record.Append("\nREFUSALS\n");

        var access = (await IdentityHttpHost.SignInAsync(host.Client, AdminName, fixture.Password)).Token;

        foreach (var (method, path) in routes)
        {
            record.Append($"\n{method} {path}\n");

            await RecordAsync(host, "nothing", method, path);
            await RecordAsync(host, "a wrong bearer", method, path, "{}", new("Bearer", "nonsense"));
            await RecordAsync(host, "an administrator", method, path, "{}", new("Bearer", access));

            if (method == "GET")
                continue;

            await RecordAsync(host, "{}", method, path, "{}");
            await RecordAsync(host, "null", method, path, "null");
            await RecordAsync(host, "no JSON", method, path, "{");
            await RecordAsync(host, "a wrong operation", method, path, "{}", new("Operation", "nonsense"));
        }

        await RecordAsync(host, "a form", "POST", Base + "login", "username=x", mediaType: "application/x-www-form-urlencoded");
        await RecordAsync(host, "the wrong method", "GET", Base + "login");
        await RecordAsync(host, "no such route", "POST", Base + "nothing", "{}");
    }

    private async Task RecordSignInAsync(ConfiguredIdentityHttpHost<IdentityTestDbContext> host)
    {
        record.Append("\nA SIGN-IN AND WHAT FOLLOWS\n\n");

        var pkce = IdentityHttpHost.Pkce();

        Task<JsonElement> Post(string name, string route, object body, string? bearer = null, string? operation = null)
        {
            AuthenticationHeaderValue? authorization = (bearer, operation) switch
            {
                ({ } token, _) => new("Bearer", token),
                (_, { } handle) => new("Operation", handle),
                _ => null,
            };

            return RecordAsync(host, $"POST {route}: {name}", "POST", Base + route, JsonSerializer.Serialize(body, body.GetType()), authorization);
        }

        await Post("a wrong password", "login", new PasswordLoginRequest(fixture.Username, "wrong", pkce.Challenge));
        await Post("nobody", "login", new PasswordLoginRequest("nobody", "wrong", pkce.Challenge));

        var first = Prop(await Post("signed in", "login", new PasswordLoginRequest(fixture.Username, fixture.Password, pkce.Challenge)), "Session");
        var second = Prop(await Post("signed in again", "login", new PasswordLoginRequest(fixture.Username, fixture.Password, pkce.Challenge)), "Session");
        var access = Text(first, "Token");

        await RecordAsync(host, "GET mfa: off", "GET", Base + "mfa", null, new("Bearer", access));
        await RecordAsync(host, "GET sessions: two", "GET", Base + "sessions", null, new("Bearer", access));

        await Post("no such device", "sessions/sign-out", new { sessionID = 999_999 }, access);
        await Post("a wrong token", "sessions/sign-out-others", new SignOutOtherDevicesRequest("nonsense"), access);

        var others = Prop(await Post("the others", "sessions/sign-out-others", new SignOutOtherDevicesRequest(Text(first, "RefreshToken")), access), "Session");

        await Post("a signed-out device", "refresh", new RenewSessionRequest(Text(second, "RefreshToken")));
        await RecordAsync(host, "GET sessions: a signed-out device", "GET", Base + "sessions", null, new("Bearer", Text(second, "Token")));

        var renewed = Prop(await Post("renewed", "refresh", new RenewSessionRequest(Text(others, "RefreshToken"))), "Session");

        access = Text(renewed, "Token");

        // An authenticator, then a sign-in that needs it.
        var start = Prop(await Post("start", "mfa/start", new StartMfaRequest(pkce.Challenge, false), access), "Challenge");
        var setup = Prop(await Post("the password", "mfa/password", new PasswordChangeProofRequest(fixture.Password, pkce.Verifier), operation: Text(start, "Handle")), "Challenge");
        var secret = Base32Encoding.ToBytes(Text(Prop(setup, "NewAuthenticator"), "Secret"));

        string Code() => new Totp(secret).ComputeTotp(fixture.Clock.GetUtcNow().UtcDateTime);

        await Post("a wrong code", "mfa/confirm", new CompleteMfaRequest("abc", pkce.Verifier), operation: Text(setup, "Handle"));
        await Post("confirmed", "mfa/confirm", new CompleteMfaRequest(Code(), pkce.Verifier), operation: Text(setup, "Handle"));

        ((ControlledClock)fixture.Clock).Advance(TimeSpan.FromSeconds(60));

        var challenge = Prop(await Post("needs the authenticator", "login", new PasswordLoginRequest(fixture.Username, fixture.Password, pkce.Challenge)), "Challenge");

        await Post("a wrong code", "login/mfa", new CompleteMfaRequest("abc", pkce.Verifier), operation: Text(challenge, "Handle"));
        await Post("a wrong verifier", "login/mfa", new CompleteMfaRequest(Code(), IdentityHttpHost.Pkce().Verifier), operation: Text(challenge, "Handle"));

        var signedIn = Prop(await Post("signed in", "login/mfa", new CompleteMfaRequest(Code(), pkce.Verifier), operation: Text(challenge, "Handle")), "Session");

        await Post("the handle once more", "login/mfa", new CompleteMfaRequest(Code(), pkce.Verifier), operation: Text(challenge, "Handle"));

        access = Text(signedIn, "Token");

        await RecordAsync(host, "GET mfa: on", "GET", Base + "mfa", null, new("Bearer", access));

        await Post("a wrong code", "mfa/turn-off", new TurnOffMfaRequest("abc"), access);

        ((ControlledClock)fixture.Clock).Advance(TimeSpan.FromSeconds(60));

        await Post("turned off", "mfa/turn-off", new TurnOffMfaRequest(Code()), access);

        var last = Prop(await Post("signed in without it", "login", new PasswordLoginRequest(fixture.Username, fixture.Password, pkce.Challenge)), "Session");

        await Post("signed out", "logout", new LogOutRequest(Text(last, "RefreshToken")));
        await Post("signed out once more", "logout", new LogOutRequest(Text(last, "RefreshToken")));
        await Post("a wrong token", "logout", new LogOutRequest("nonsense"));
    }

    private async Task<JsonElement> RecordAsync(
        ConfiguredIdentityHttpHost<IdentityTestDbContext> host,
        string name,
        string method,
        string path,
        string? body = null,
        AuthenticationHeaderValue? authorization = null,
        string mediaType = "application/json")
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);

        request.Headers.Authorization = authorization;

        if (body is not null && method != "GET")
            request.Content = new StringContent(body, Encoding.UTF8, mediaType);

        using var response = await host.Client.SendAsync(request, Ct);

        var headers = Headers
            .Select(x => (Name: x, Values: response.Headers.TryGetValues(x, out var all) || response.Content.Headers.TryGetValues(x, out all) ? all : null))
            .Where(x => x.Values is not null)
            .Select(x => $"{x.Name}: {Hidden(string.Join(", ", x.Values!))}");

        var text = await response.Content.ReadAsStringAsync(Ct);

        record.Append($"  {name} -> {(int)response.StatusCode} [{string.Join("; ", headers)}] {response.Content.Headers.ContentType}\n");

        if (text.Length == 0)
            return default;

        var answer = JsonDocument.Parse(text).RootElement.Clone();

        record.Append($"    {Shape(answer, "")}\n");

        return answer;
    }

    // Tokens, handles and codes differ from run to run: only that there is one is recorded.
    private static string Hidden(string value) => LongValue().Replace(value, "<text>");

    [GeneratedRegex("[A-Za-z0-9_-]{24,}")]
    private static partial Regex LongValue();

    // The names, their order and their types; the values where they are names of things or small numbers.
    private static string Shape(JsonElement value, string name) => value.ValueKind switch
    {
        JsonValueKind.Object => "{" + string.Join(", ", value.EnumerateObject().Select(x => $"{x.Name}: {Shape(x.Value, x.Name)}")) + "}",
        JsonValueKind.Array => "[" + string.Join(", ", value.EnumerateArray().Select(x => Shape(x, name))) + "]",
        JsonValueKind.String => Word().IsMatch(value.GetString()!) ? $"\"{value.GetString()}\"" : "<text>",
        JsonValueKind.Number => value.TryGetInt64(out var number) && number < 100 && !name.EndsWith("ID", StringComparison.OrdinalIgnoreCase) ? number.ToString() : "<number>",
        _ => value.GetRawText(),
    };

    [GeneratedRegex("^[A-Za-z]{1,40}$")]
    private static partial Regex Word();

    private static JsonElement Prop(JsonElement element, string name)
    {
        return element.EnumerateObject().First(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)).Value;
    }

    private static string Text(JsonElement element, string name) => Prop(element, name).GetString()!;
}
