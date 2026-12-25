using System.Data.Common;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using Xunit;

namespace ShiftIdentity.Tests.Sqlite;

/// <summary>
/// For the tests of the exact status code and body of a route, field by field: a client of another version reads them.
/// </summary>
public abstract partial class ExactAnswers(SqliteIdentityFixture fixture) : IAsyncLifetime
{
    protected const string InvalidRequest = """400 {"kind":"refused","code":0,"passwordFailure":null}""";
    protected const string InvalidProof = """400 {"kind":"refused","code":1,"passwordFailure":null}""";
    protected const string InvalidGrant = """400 {"kind":"refused","code":2,"passwordFailure":null}""";
    protected const string Stale = """409 {"kind":"refused","code":3,"passwordFailure":null}""";
    protected const string Expired = """400 {"kind":"refused","code":4,"passwordFailure":null}""";
    protected const string AttemptsExhausted = """400 {"kind":"refused","code":5,"passwordFailure":null}""";
    protected const string AccountUnavailable = """400 {"kind":"refused","code":6,"passwordFailure":null}""";
    protected const string ClientDenied = """400 {"kind":"refused","code":7,"passwordFailure":null}""";
    protected const string Unavailable = """503 {"kind":"refused","code":8,"passwordFailure":null}""";
    protected const string SignInAgain = """403 {"kind":"refused","code":11,"passwordFailure":null}""";

    private protected ControlledClock Clock { get; } = new(new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero));

    /// <summary>Whether the user starts with an authenticator.</summary>
    protected virtual bool Mfa => false;

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        fixture.Clock = Clock;

        await fixture.ResetAsync(mfa: Mfa);

        fixture.RotateRefreshTokens(true);
    }

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);

        return ValueTask.CompletedTask;
    }

    protected async Task<TokenDTO> SignInAsync(IdentityHttpHost host, string? userAgent = null)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/identity/v2/login")
        {
            Content = JsonContent.Create(new PasswordLoginRequest(fixture.Username, fixture.Password, IdentityHttpHost.Pkce().Challenge)),
        };

        if (userAgent is not null)
            message.Headers.TryAddWithoutValidation("User-Agent", userAgent);

        return Assert.IsType<SessionIssued>(await IdentityHttpHost.Read(await host.Client.SendAsync(message, Ct))).Session;
    }

    /// <summary>The status code and the body as it was sent. Without a body it is a GET.</summary>
    protected static async Task<string> SendAsync(IdentityHttpHost host, string route, string? token, object? body = null, string scheme = "Bearer")
    {
        using var message = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, "api/identity/v2/" + route);

        if (body is not null)
            message.Content = JsonContent.Create(body, body.GetType());

        if (token is not null)
            message.Headers.Authorization = new AuthenticationHeaderValue(scheme, token);

        using var response = await host.Client.SendAsync(message, Ct);

        Assert.Equal("application/json; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());

        return $"{(int)response.StatusCode} {Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(Ct))}";
    }

    /// <summary>The answer is a new session of the user, every field of it in its place.</summary>
    protected void AssertSession(TokenDTO signedIn, string answer) =>
        Assert.Equal("200 " + SessionOf(signedIn), Tokens().Replace(answer, "oken\":\"…\""));

    /// <summary>The answer is a change of the authenticator with a new session of the user, every field of it in its place.</summary>
    protected void AssertMfaChanged(TokenDTO signedIn, string answer) =>
        Assert.Equal(
            $$"""200 {"kind":"mfaChanged","continuation":{{SessionOf(signedIn)}},"passwordAlsoChanged":false}""",
            Tokens().Replace(answer, "oken\":\"…\""));

    private string SessionOf(TokenDTO signedIn)
    {
        var user = $$"""{"id":"{{signedIn.UserData.ID}}","username":"{{fixture.Username}}","fullName":"{{signedIn.UserData.FullName}}","emails":null""";

        return """{"kind":"session","session":{"token":"…","tokenLifeTimeInSeconds":900,"refreshToken":"…","refreshTokenLifeTimeInSeconds":2592000""" +
            $$""","flow":0,"userData":{{user}}""" +
            ""","phones":null,"userSignature":null,"companyType":0}}}""";
    }

    protected async Task UpdateUserAsync(Action<User> change)
    {
        await using var db = fixture.CreateContext();

        change(await db.Users.SingleAsync(x => x.ID == fixture.UserID, Ct));

        await db.SaveChangesAsync(Ct);
    }

    protected async Task UpdateStateAsync(Action<UserSecurityState> change)
    {
        await using var db = fixture.CreateContext();

        change(await db.Set<UserSecurityState>().SingleAsync(x => x.UserID == fixture.UserID, Ct));

        await db.SaveChangesAsync(Ct);
    }

    protected async Task UpdatePolicyAsync(Action<AuthenticationPolicyState> change)
    {
        await using var db = fixture.CreateContext();

        change(await db.Set<AuthenticationPolicyState>().SingleAsync(Ct));

        await db.SaveChangesAsync(Ct);
    }

    /// <summary>The answer is a step, with a handle and a new authenticator only when it says so; both are hidden in it.</summary>
    protected static string Step(int step, string expiresAt, int purpose = 1, bool handle = false, bool newAuthenticator = false) =>
        $$$"""200 {"kind":"challenge","challenge":{"step":{{{step}}},"handle":{{{(handle ? "\"…\"" : "null")}}},"expiresAt":"2026-01-05T{{{expiresAt}}}+00:00","purpose":{{{purpose}}},"newAuthenticator":""" +
        (newAuthenticator ? """{"secret":"…","uri":"…","svg":"…"}""" : "null") +
        ""","provider":null}}""";

    /// <summary>An answer with what is random in a step hidden.</summary>
    protected static string Hidden(string answer) => Handles().Replace(answer, "\"$1\":\"…\"");

    [GeneratedRegex("\"(handle|secret|uri|svg)\":\"(?:[^\"\\\\]|\\\\.)+\"")]
    private static partial Regex Handles();

    [GeneratedRegex("oken\":\"[^\"]+\"")]
    private static partial Regex Tokens();

    /// <summary>Fails every commit while it is on: the database is gone, or another change came first.</summary>
    protected sealed class CommitFault(bool conflict) : DbTransactionInterceptor
    {
        public bool On { get; set; }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (!On)
                return ValueTask.FromResult(result);

            throw conflict
                ? new DbUpdateConcurrencyException("A change at the same time.")
                : new IOException("The database is gone.");
        }
    }
}
