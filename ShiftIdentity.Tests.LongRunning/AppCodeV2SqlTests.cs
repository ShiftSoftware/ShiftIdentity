using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OtpNet;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Core.DTOs.Auth;
using ShiftSoftware.ShiftIdentity.Core.Models;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using Xunit;

namespace ShiftIdentity.Tests;

/// <summary>
/// The redirect sign-in on the v2 addresses: v2/app-code creates the code, v2/app-code/token exchanges it, and
/// v2/refresh renews the app's session. They run the same code as the deployed addresses (AppCodeSqlTests), so these
/// are the same cases with v2 answers. Some cases send the same request to both addresses and compare the results.
/// </summary>
[Collection("Identity SQL")]
[Trait("Category", "Sql")]
public sealed class AppCodeV2SqlTests(SqlIdentityFixture fixture)
{
    private const string Target = "other-client";

    private const string ReturnUrl = "/orders?view=recent#selected";

    // The claims a moved or renewed session keeps from the session it came from.
    private static readonly string[] CarriedClaims =
    [
        "shift_uid",
        "shift_sv",
        "shift_policy",
        "shift_factor",
        "shift_mfa",
        "auth_time",
        "sub",
    ];

    // The claims that say which client a session belongs to.
    private static readonly string[] ClientClaims =
    [
        "shift_client",
        "shift_resource",
        "shift_external",
        "shift_app",
    ];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Create_exchange_and_renew_on_v2(bool mfa)
    {
        var session = await PrepareAsync(mfa);
        var verifier = Guid.NewGuid().ToString();
        using var host = new LegacyIdentityHttpHost<IdentityTestDbContext>(fixture, authority: true);

        using var created = await PostCreateAsync(
            host.Client,
            session.Token,
            verifier,
            challenge: HashService.SHA512GenerateHash(verifier).ToLowerInvariant());

        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        Assert.Contains("no-store", created.Headers.CacheControl!.ToString());
        Assert.Equal("no-referrer", Assert.Single(created.Headers.GetValues("Referrer-Policy")));

        var json = await created.Content.ReadAsStringAsync();

        Assert.StartsWith("{\"kind\":\"appCode\"", json);
        Assert.DoesNotContain(verifier, json);
        Assert.DoesNotContain("codeChallenge", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("userID", json, StringComparison.OrdinalIgnoreCase);

        var code = Assert.IsType<AppCodeIssued>(JsonSerializer.Deserialize<AuthOutcome>(json, JsonSerializerOptions.Web));

        Assert.Equal(Target, code.AppId);
        Assert.Equal("Other", code.AppDisplayName);
        Assert.Equal("https://other.invalid/callback", code.RedirectUri);
        Assert.Equal(ReturnUrl, code.ReturnUrl);

        var stored = await ReadOperationAsync(code.Code);

        Assert.Equal(AuthenticationOperationPurpose.AppExchange, stored.Purpose);
        Assert.Equal(AuthenticationOperationState.AwaitingAppExchange, stored.State);
        Assert.Equal(TimeSpan.FromMinutes(5), stored.ExpiresAt - stored.CreatedAt);
        Assert.True((code.ExpiresAt - stored.ExpiresAt).Duration() < TimeSpan.FromMilliseconds(10));
        Assert.Equal(fixture.UserID, stored.UserID);
        Assert.Equal(Target, stored.ClientID);
        Assert.Equal(Target, stored.Audience);
        Assert.True(stored.External);
        Assert.Equal(mfa, stored.SessionMfaSatisfied);
        Assert.Equal(128, stored.CodeChallenge.Length);

        using var exchangedResponse = await PostExchangeAsync(host.Client, code.Code, verifier);

        Assert.Contains("no-store", exchangedResponse.Headers.CacheControl!.ToString());

        var exchanged = (await ExpectAsync<SessionIssued>(exchangedResponse)).Session;

        AssertAppSession(exchanged, stored.AppBinding!);
        AssertCarried(session, exchanged);

        var renewed = (await ExpectAsync<SessionIssued>(await PostRefreshAsync(host.Client, exchanged.RefreshToken))).Session;

        AssertAppSession(renewed, stored.AppBinding!);
        AssertCarried(session, renewed);

        // The code is spent: a second exchange is refused, and the operation keeps nothing that proves the session.
        var again = await ExpectAsync<AuthenticationRefused>(
            await PostExchangeAsync(host.Client, code.Code, verifier),
            HttpStatusCode.BadRequest);

        Assert.Equal(AuthenticationFailure.InvalidGrant, again.Code);

        var completed = await ReadOperationAsync(code.Code);

        Assert.Equal(AuthenticationOperationState.Completed, completed.State);
        Assert.Empty(completed.CodeChallenge);
        Assert.Null(completed.AppBinding);
        Assert.Null(completed.SessionAuthenticatedAt);

        await using var db = fixture.CreateContext();

        Assert.Single(await db.Set<AuthenticationAuditEvent>()
            .Where(x => x.Outcome == "AppCodeExchanged")
            .ToListAsync());
    }

    // The deployed address answers 400 in every case (AppCodeSqlTests). A step the user owes is a challenge on v2.
    [Theory]
    [InlineData("version", "refused", nameof(AuthenticationFailure.StaleOperation))]
    [InlineData("policy", "refused", nameof(AuthenticationFailure.StaleOperation))]
    [InlineData("factor", "refused", nameof(AuthenticationFailure.StaleOperation))]
    [InlineData("inactive", "refused", nameof(AuthenticationFailure.AccountUnavailable))]
    [InlineData("deleted", "refused", nameof(AuthenticationFailure.AccountUnavailable))]
    [InlineData("password", "challenge", nameof(AuthenticationStep.PasswordChange))]
    [InlineData("recovery", "challenge", nameof(AuthenticationStep.MfaRecovery))]
    [InlineData("email", "challenge", nameof(AuthenticationStep.EmailVerification))]
    [InlineData("enrollment", "challenge", nameof(AuthenticationStep.NewMfa))]
    [InlineData("app-deleted", "refused", nameof(AuthenticationFailure.StaleOperation))]
    [InlineData("app-secret", "refused", nameof(AuthenticationFailure.StaleOperation))]
    [InlineData("redirect", "refused", nameof(AuthenticationFailure.StaleOperation))]
    public async Task Current_state_refuses_the_v2_exchange_without_consuming_or_issuing(string change, string kind, string reason)
    {
        var session = await PrepareAsync();
        using var host = new LegacyIdentityHttpHost<IdentityTestDbContext>(fixture, authority: true);
        var verifier = Guid.NewGuid().ToString();
        var code = await ExpectAsync<AppCodeIssued>(await PostCreateAsync(host.Client, session.Token, verifier));

        await ChangeAsync(change);

        await AssertNotIssuedAsync(await PostExchangeAsync(host.Client, code.Code, verifier), kind, reason);

        Assert.Equal(AuthenticationOperationState.AwaitingAppExchange, (await ReadOperationAsync(code.Code)).State);

        await using var db = fixture.CreateContext();

        Assert.False(await db.Set<AuthenticationAuditEvent>().AnyAsync(x => x.Outcome == "AppCodeExchanged"));
    }

    [Theory]
    [InlineData("version", "refused", nameof(AuthenticationFailure.StaleOperation))]
    [InlineData("policy", "refused", nameof(AuthenticationFailure.StaleOperation))]
    [InlineData("factor", "refused", nameof(AuthenticationFailure.StaleOperation))]
    [InlineData("inactive", "refused", nameof(AuthenticationFailure.AccountUnavailable))]
    [InlineData("deleted", "refused", nameof(AuthenticationFailure.AccountUnavailable))]
    [InlineData("password", "challenge", nameof(AuthenticationStep.PasswordChange))]
    [InlineData("recovery", "challenge", nameof(AuthenticationStep.MfaRecovery))]
    [InlineData("email", "challenge", nameof(AuthenticationStep.EmailVerification))]
    // The store finds no client for a deleted app: a conflict, answered as StaleOperation.
    [InlineData("app-deleted", "refused", nameof(AuthenticationFailure.StaleOperation))]
    [InlineData("app-secret", "refused", nameof(AuthenticationFailure.ClientDenied))]
    [InlineData("redirect", "refused", nameof(AuthenticationFailure.ClientDenied))]
    public async Task V2_refresh_rechecks_app_and_security_state(string change, string kind, string reason)
    {
        var session = await PrepareAsync();
        using var host = new LegacyIdentityHttpHost<IdentityTestDbContext>(fixture, authority: true);
        var verifier = Guid.NewGuid().ToString();
        var code = await ExpectAsync<AppCodeIssued>(await PostCreateAsync(host.Client, session.Token, verifier));
        var token = (await ExpectAsync<SessionIssued>(await PostExchangeAsync(host.Client, code.Code, verifier))).Session;

        await ChangeAsync(change);

        using var response = await PostRefreshAsync(host.Client, token.RefreshToken);

        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());

        await AssertNotIssuedAsync(response, kind, reason);
    }

    [Theory]
    [InlineData("version", "refused", nameof(AuthenticationFailure.StaleOperation))]
    [InlineData("factor", "refused", nameof(AuthenticationFailure.StaleOperation))]
    [InlineData("password", "challenge", nameof(AuthenticationStep.PasswordChange))]
    [InlineData("recovery", "challenge", nameof(AuthenticationStep.MfaRecovery))]
    [InlineData("app-secret", "refused", nameof(AuthenticationFailure.ClientDenied))]
    public async Task Code_creation_on_v2_checks_current_state_before_storing(string change, string kind, string reason)
    {
        var session = await PrepareAsync();

        await ChangeAsync(change);

        using var host = new LegacyIdentityHttpHost<IdentityTestDbContext>(fixture, authority: true);

        await AssertNotIssuedAsync(await PostCreateAsync(host.Client, session.Token, Guid.NewGuid().ToString()), kind, reason);

        await using var db = fixture.CreateContext();

        Assert.False(await db.Set<AuthenticationOperation>().AnyAsync());
    }

    [Theory]
    [InlineData("https://outside.invalid")]
    [InlineData("//outside.invalid")]
    [InlineData("\\outside.invalid")]
    [InlineData("/orders\r\nLocation: https://outside.invalid")]
    public async Task Absolute_or_unsafe_return_urls_are_refused_on_v2(string returnUrl)
    {
        var session = await PrepareAsync();
        using var host = new LegacyIdentityHttpHost<IdentityTestDbContext>(fixture, authority: true);

        var refused = await ExpectAsync<AuthenticationRefused>(
            await PostCreateAsync(host.Client, session.Token, Guid.NewGuid().ToString(), returnUrl: returnUrl),
            HttpStatusCode.BadRequest);

        Assert.Equal(AuthenticationFailure.InvalidRequest, refused.Code);

        await using var db = fixture.CreateContext();

        Assert.False(await db.Set<AuthenticationOperation>().AnyAsync());
    }

    [Fact]
    public async Task A_code_without_a_return_url_answers_null()
    {
        var session = await PrepareAsync();
        using var host = new LegacyIdentityHttpHost<IdentityTestDbContext>(fixture, authority: true);

        var code = await ExpectAsync<AppCodeIssued>(
            await PostCreateAsync(host.Client, session.Token, Guid.NewGuid().ToString(), returnUrl: null));

        Assert.Null(code.ReturnUrl);
    }

    // Wrong verifiers sent to either address, on either host, count against the same five attempts.
    [Fact]
    public async Task Wrong_app_cannot_consume_and_wrong_verifiers_share_a_five_attempt_limit_across_addresses()
    {
        var session = await PrepareAsync();
        using var one = new LegacyIdentityHttpHost<IdentityTestDbContext>(fixture, authority: true);
        using var two = new LegacyIdentityHttpHost<IdentityTestDbContext>(fixture, authority: true);
        var verifier = Guid.NewGuid().ToString();
        var code = await ExpectAsync<AppCodeIssued>(await PostCreateAsync(one.Client, session.Token, verifier));

        var wrongApp = await ExpectAsync<AuthenticationRefused>(
            await PostExchangeAsync(two.Client, code.Code, verifier, "test-client"),
            HttpStatusCode.BadRequest);

        Assert.Equal(AuthenticationFailure.InvalidGrant, wrongApp.Code);
        Assert.Equal(0, (await ReadOperationAsync(code.Code)).FailedAttempts);

        for (var i = 0; i < 5; i++)
        {
            var wrongVerifier = Guid.NewGuid().ToString();

            if (i % 2 == 0)
            {
                var refused = await ExpectAsync<AuthenticationRefused>(
                    await PostExchangeAsync(one.Client, code.Code, wrongVerifier),
                    HttpStatusCode.BadRequest);

                Assert.Equal(AuthenticationFailure.InvalidProof, refused.Code);
            }
            else
            {
                using var deployed = await PostDeployedExchangeAsync(two.Client, code.Code, wrongVerifier);

                Assert.Equal(HttpStatusCode.BadRequest, deployed.StatusCode);
            }
        }

        var locked = await ReadOperationAsync(code.Code);

        Assert.Equal(5, locked.FailedAttempts);
        Assert.Equal(AuthenticationOperationState.Locked, locked.State);
        Assert.Empty(locked.CodeChallenge);

        var afterLock = await ExpectAsync<AuthenticationRefused>(
            await PostExchangeAsync(two.Client, code.Code, verifier),
            HttpStatusCode.BadRequest);

        Assert.Equal(AuthenticationFailure.InvalidGrant, afterLock.Code);
    }

    [Fact]
    public async Task A_single_wrong_verifier_does_not_consume_a_v2_code()
    {
        var session = await PrepareAsync();
        using var host = new LegacyIdentityHttpHost<IdentityTestDbContext>(fixture, authority: true);
        var verifier = Guid.NewGuid().ToString();
        var code = await ExpectAsync<AppCodeIssued>(await PostCreateAsync(host.Client, session.Token, verifier));

        var wrong = await ExpectAsync<AuthenticationRefused>(
            await PostExchangeAsync(host.Client, code.Code, Guid.NewGuid().ToString()),
            HttpStatusCode.BadRequest);

        Assert.Equal(AuthenticationFailure.InvalidProof, wrong.Code);

        await ExpectAsync<SessionIssued>(await PostExchangeAsync(host.Client, code.Code, verifier));
    }

    [Fact]
    public async Task V2_codes_have_five_minutes_without_borrowing_a_sensitive_proof_deadline()
    {
        var session = await PrepareAsync();
        var clock = new ControlledClock(DateTimeOffset.UtcNow.AddMinutes(6));
        fixture.Clock = clock;

        try
        {
            using var host = new LegacyIdentityHttpHost<IdentityTestDbContext>(fixture, authority: true);
            var verifier = Guid.NewGuid().ToString();
            var code = await ExpectAsync<AppCodeIssued>(await PostCreateAsync(host.Client, session.Token, verifier));

            Assert.Equal(clock.GetUtcNow().AddMinutes(5), code.ExpiresAt);

            clock.Advance(TimeSpan.FromSeconds(299));

            var token = (await ExpectAsync<SessionIssued>(await PostExchangeAsync(host.Client, code.Code, verifier))).Session;

            Assert.Equal(Claim(session.Token, "auth_time"), Claim(token.Token, "auth_time"));

            var expired = await ExpectAsync<AppCodeIssued>(await PostCreateAsync(host.Client, session.Token, verifier));

            clock.Advance(TimeSpan.FromMinutes(5));

            var refused = await ExpectAsync<AuthenticationRefused>(
                await PostExchangeAsync(host.Client, expired.Code, verifier),
                HttpStatusCode.BadRequest);

            Assert.Equal(AuthenticationFailure.Expired, refused.Code);

            await using var db = fixture.CreateContext();

            Assert.Equal(1, await new SqlIdentitySecurityStore(db) { Clock = clock }.CleanupAsync());

            var cleared = await ReadOperationAsync(expired.Code);

            Assert.Equal(AuthenticationOperationState.Cancelled, cleared.State);
            Assert.Empty(cleared.CodeChallenge);
            Assert.Null(cleared.AppBinding);
        }
        finally
        {
            fixture.Clock = TimeProvider.System;
        }
    }

    // v2/app-code takes Identity's own access token only. The deployed address answers 401 here; v2 answers refused.
    [Fact]
    public async Task Only_identitys_own_access_token_creates_a_v2_code()
    {
        var session = await PrepareAsync();
        using var host = new LegacyIdentityHttpHost<IdentityTestDbContext>(fixture, authority: true);
        var verifier = Guid.NewGuid().ToString();
        var code = await ExpectAsync<AppCodeIssued>(await PostCreateAsync(host.Client, session.Token, verifier));
        var token = (await ExpectAsync<SessionIssued>(await PostExchangeAsync(host.Client, code.Code, verifier))).Session;

        foreach (var credential in new string?[] { token.Token, token.RefreshToken, session.RefreshToken, null })
        {
            var refused = await ExpectAsync<AuthenticationRefused>(
                await PostCreateAsync(host.Client, credential, verifier),
                HttpStatusCode.BadRequest);

            Assert.Equal(AuthenticationFailure.InvalidGrant, refused.Code);
        }
    }

    [Theory]
    [InlineData("challenge", nameof(AuthenticationFailure.InvalidRequest))]
    [InlineData("verifier", nameof(AuthenticationFailure.InvalidRequest))]
    [InlineData("empty-code", nameof(AuthenticationFailure.InvalidRequest))]
    [InlineData("release-check", nameof(AuthenticationFailure.InvalidRequest))]
    [InlineData("purpose", nameof(AuthenticationFailure.InvalidGrant))]
    [InlineData("missing-code", nameof(AuthenticationFailure.InvalidGrant))]
    [InlineData("missing-app", nameof(AuthenticationFailure.StaleOperation))]
    public async Task Invalid_protocol_or_operation_context_cannot_issue_on_v2(string scenario, string reason)
    {
        var session = await PrepareAsync();
        using var host = new LegacyIdentityHttpHost<IdentityTestDbContext>(fixture, authority: true);
        var verifier = Guid.NewGuid().ToString();

        // The Blazor package sends this empty exchange before it ends a session on a refusal. A host on this release
        // answers 400. An older host has no such address and answers 404.
        if (scenario == "release-check")
        {
            await AssertNotIssuedAsync(
                await PostExchangeAsync(host.Client, Guid.Empty, "", appId: ""),
                "refused",
                reason);

            return;
        }

        if (scenario == "challenge")
        {
            await AssertNotIssuedAsync(
                await PostCreateAsync(host.Client, session.Token, verifier, challenge: IdentityHttpHost.Pkce().Challenge),
                "refused",
                reason);

            return;
        }

        if (scenario == "missing-app")
        {
            await AssertNotIssuedAsync(
                await PostCreateAsync(host.Client, session.Token, verifier, appId: "missing-app"),
                "refused",
                reason);

            return;
        }

        var code = await CodeForAsync(scenario, host, session, verifier);
        var sentVerifier = scenario == "verifier" ? "invalid" : verifier;

        await AssertNotIssuedAsync(await PostExchangeAsync(host.Client, code, sentVerifier), "refused", reason);
    }

    // The deployed address answers 400 for every case here, and 200 with the same code, app and session when both
    // addresses issue.
    [Theory]
    [InlineData("none")]
    [InlineData("version")]
    [InlineData("password")]
    [InlineData("app-secret")]
    [InlineData("wrong-app")]
    [InlineData("wrong-verifier")]
    public async Task Both_addresses_decide_the_same_for_the_same_request(string scenario)
    {
        var session = await PrepareAsync();
        using var host = new LegacyIdentityHttpHost<IdentityTestDbContext>(fixture, authority: true);
        var verifier = Guid.NewGuid().ToString();

        var deployedCode = await DeployedEntityAsync<AuthCodeModel>(
            await PostDeployedCreateAsync(host.Client, session.Token, verifier));
        var v2Code = await ExpectAsync<AppCodeIssued>(await PostCreateAsync(host.Client, session.Token, verifier));

        Assert.Equal(deployedCode.AppId, v2Code.AppId);
        Assert.Equal(deployedCode.AppDisplayName, v2Code.AppDisplayName);
        Assert.Equal(deployedCode.RedirectUri, v2Code.RedirectUri);
        Assert.Equal(deployedCode.ReturnUrl, v2Code.ReturnUrl);

        var deployedStored = await ReadOperationAsync(deployedCode.Code);
        var v2Stored = await ReadOperationAsync(v2Code.Code);

        Assert.Equal(deployedStored.AppBinding, v2Stored.AppBinding);
        Assert.Equal(deployedStored.ExpiresAt - deployedStored.CreatedAt, v2Stored.ExpiresAt - v2Stored.CreatedAt);

        if (scenario is "version" or "password" or "app-secret")
        {
            await ChangeAsync(scenario);
        }

        var appId = scenario == "wrong-app" ? "test-client" : Target;
        var sentVerifier = scenario == "wrong-verifier" ? Guid.NewGuid().ToString() : verifier;

        using var deployedResponse = await PostDeployedExchangeAsync(host.Client, deployedCode.Code, sentVerifier, appId);
        using var v2Response = await PostExchangeAsync(host.Client, v2Code.Code, sentVerifier, appId);

        var v2Outcome = await v2Response.Content.ReadFromJsonAsync<AuthOutcome>();

        Assert.Equal(deployedResponse.StatusCode == HttpStatusCode.OK, v2Outcome is SessionIssued);

        var deployedAfter = await ReadOperationAsync(deployedCode.Code);
        var v2After = await ReadOperationAsync(v2Code.Code);

        Assert.Equal(deployedAfter.State, v2After.State);
        Assert.Equal(deployedAfter.FailedAttempts, v2After.FailedAttempts);

        if (v2Outcome is not SessionIssued v2Session)
        {
            Assert.Equal(HttpStatusCode.BadRequest, deployedResponse.StatusCode);

            return;
        }

        var deployedSession = (await deployedResponse.Content.ReadFromJsonAsync<ShiftEntityResponse<TokenDTO>>())!.Entity!;

        AssertSameSession(deployedSession, v2Session.Session);

        var deployedRenewed = await DeployedEntityAsync<TokenDTO>(
            await PostDeployedRefreshAsync(host.Client, deployedSession.RefreshToken));
        var v2Renewed = (await ExpectAsync<SessionIssued>(await PostRefreshAsync(host.Client, v2Session.Session.RefreshToken))).Session;

        AssertSameSession(deployedRenewed, v2Renewed);
    }

    // An app's session renews into a session of the same app. Identity's own session renews into Identity's own
    // session, and only at the Identity it belongs to.
    [Fact]
    public async Task V2_refresh_never_moves_a_session_to_another_client()
    {
        var session = await PrepareAsync();
        using var host = new LegacyIdentityHttpHost<IdentityTestDbContext>(fixture, authority: true);
        var verifier = Guid.NewGuid().ToString();
        var code = await ExpectAsync<AppCodeIssued>(await PostCreateAsync(host.Client, session.Token, verifier));
        var app = (await ExpectAsync<SessionIssued>(await PostExchangeAsync(host.Client, code.Code, verifier))).Session;
        var binding = Claim(app.RefreshToken, "shift_app");

        var appRenewed = (await ExpectAsync<SessionIssued>(await PostRefreshAsync(host.Client, app.RefreshToken))).Session;

        AssertAppSession(appRenewed, binding);

        var identityRenewed = (await ExpectAsync<SessionIssued>(await PostRefreshAsync(host.Client, session.RefreshToken))).Session;

        foreach (var token in new[] { identityRenewed.Token, identityRenewed.RefreshToken })
        {
            Assert.Equal("test-client", Claim(token, "shift_client"));
            Assert.Equal("false", Claim(token, "shift_external"));
            Assert.Null(Claim(token, "shift_app"));
        }

        Assert.Equal("test-api", Assert.Single(Read(identityRenewed.Token).Audiences));

        using var anotherIdentity = new IdentityHttpHost(fixture, new AuthenticationClient("another-client", "another-api"));

        var refused = await ExpectAsync<AuthenticationRefused>(
            await PostRefreshAsync(anotherIdentity.Client, session.RefreshToken),
            HttpStatusCode.BadRequest);

        Assert.Equal(AuthenticationFailure.InvalidGrant, refused.Code);
    }

    [Fact]
    public async Task V2_refresh_refuses_old_format_tokens_that_the_deployed_address_exchanges()
    {
        await PrepareAsync();
        using var host = new LegacyIdentityHttpHost<IdentityTestDbContext>(fixture, authority: true);
        using var oldAuthority = new LegacyIdentityHttpHost<IdentityTestDbContext>(fixture);
        var legacy = (await oldAuthority.DirectSignInAsync(fixture.Username, fixture.Password))!;

        var refused = await ExpectAsync<AuthenticationRefused>(
            await PostRefreshAsync(host.Client, legacy.RefreshToken),
            HttpStatusCode.BadRequest);

        Assert.Equal(AuthenticationFailure.InvalidGrant, refused.Code);

        await using (var db = fixture.CreateContext())
        {
            Assert.False(await db.Set<AuthenticationOperation>().AnyAsync(x =>
                x.Purpose == AuthenticationOperationPurpose.LegacyRefreshExchange));
        }

        await DeployedEntityAsync<TokenDTO>(await PostDeployedRefreshAsync(host.Client, legacy.RefreshToken));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task V2_refresh_records_last_seen_only_on_success(bool appSession, bool existingLog)
    {
        var session = await PrepareAsync();
        var clock = new ControlledClock(DateTimeOffset.UtcNow.AddSeconds(5));
        fixture.Clock = clock;

        try
        {
            using var host = new LegacyIdentityHttpHost<IdentityTestDbContext>(fixture, authority: true);
            var refreshToken = session.RefreshToken;

            if (appSession)
            {
                var verifier = Guid.NewGuid().ToString();
                var code = await ExpectAsync<AppCodeIssued>(await PostCreateAsync(host.Client, session.Token, verifier));

                refreshToken = (await ExpectAsync<SessionIssued>(await PostExchangeAsync(host.Client, code.Code, verifier)))
                    .Session
                    .RefreshToken;
            }

            await SetLastSeenAsync(existingLog ? DateTimeOffset.UtcNow.AddDays(-1) : null);

            await ExpectAsync<SessionIssued>(await PostRefreshAsync(host.Client, refreshToken));

            var admittedAt = clock.GetUtcNow();

            Assert.Equal(admittedAt, await ReadLastSeenAsync());

            await ChangeAsync("version");

            clock.Advance(TimeSpan.FromSeconds(10));

            var refused = await ExpectAsync<AuthenticationRefused>(
                await PostRefreshAsync(host.Client, refreshToken),
                HttpStatusCode.Conflict);

            Assert.Equal(AuthenticationFailure.StaleOperation, refused.Code);
            Assert.Equal(admittedAt, await ReadLastSeenAsync());
        }
        finally
        {
            fixture.Clock = TimeProvider.System;
        }
    }

    private async Task<TokenDTO> PrepareAsync(bool mfa = false)
    {
        fixture.Clock = TimeProvider.System;

        await fixture.ResetAsync(mfa);

        await using (var db = fixture.CreateContext())
        {
            var apps = await db.Apps.IgnoreQueryFilters().ToListAsync();

            foreach (var app in apps)
            {
                app.IsDeleted = false;
                app.AppSecret = null;
                app.RedirectUri = app.AppId == Target ? "https://other.invalid/callback" : "https://client.invalid/callback";
            }

            await db.SaveChangesAsync();
        }

        using var host = new IdentityHttpHost(fixture);
        var pkce = IdentityHttpHost.Pkce();
        var outcome = await host.LoginAsync(fixture, pkce.Challenge);

        if (outcome is ChallengeRequired challenge)
        {
            var totp = new Totp(fixture.FactorSecret).ComputeTotp(fixture.Clock.GetUtcNow().UtcDateTime);

            outcome = await host.CompleteAsync(challenge.Challenge.Handle!, totp, pkce.Verifier);
        }

        return Assert.IsType<SessionIssued>(outcome).Session;
    }

    private async Task ChangeAsync(string change)
    {
        await using var db = fixture.CreateContext();
        var state = await db.Set<UserSecurityState>().SingleAsync(x => x.UserID == fixture.UserID);
        var user = await db.Users.SingleAsync(x => x.ID == fixture.UserID);
        var policy = await db.Set<AuthenticationPolicyState>().SingleAsync();
        var app = await db.Apps.SingleAsync(x => x.AppId == Target);

        switch (change)
        {
            case "version":
                state.SecurityVersion++;
                break;
            case "policy":
                policy.Revision++;
                break;
            case "factor":
                state.FactorGeneration++;
                break;
            case "inactive":
                user.IsActive = false;
                break;
            case "deleted":
                user.IsDeleted = true;
                break;
            case "password":
                user.RequireChangePassword = true;
                break;
            case "recovery":
                state.LocalMfaRecoveryRequired = true;
                break;
            case "email":
                user.Email = "synthetic@example.invalid";
                policy.RequireVerifiedEmail = true;
                break;
            case "enrollment":
                policy.MfaMandatory = true;
                break;
            case "app-deleted":
                app.IsDeleted = true;
                break;
            case "app-secret":
                app.AppSecret = "synthetic-secret";
                break;
            case "redirect":
                app.RedirectUri = "https://changed.invalid/callback";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(change), change, null);
        }

        await db.SaveChangesAsync();
    }

    // The ID of an operation for an exchange: a real code, a random one, an empty one, or a password-change operation.
    private async Task<Guid> CodeForAsync(
        string scenario,
        LegacyIdentityHttpHost<IdentityTestDbContext> host,
        TokenDTO session,
        string verifier)
    {
        if (scenario == "missing-code")
        {
            return Guid.NewGuid();
        }

        if (scenario == "empty-code")
        {
            return Guid.Empty;
        }

        if (scenario == "purpose")
        {
            using var staged = new IdentityHttpHost(fixture);

            Assert.IsType<ChallengeRequired>(await staged.StartPasswordChangeAsync(session.Token, IdentityHttpHost.Pkce().Challenge));

            await using var db = fixture.CreateContext();

            return (await db.Set<AuthenticationOperation>().SingleAsync()).ID;
        }

        return (await ExpectAsync<AppCodeIssued>(await PostCreateAsync(host.Client, session.Token, verifier))).Code;
    }

    private async Task SetLastSeenAsync(DateTimeOffset? lastSeen)
    {
        await using var db = fixture.CreateContext();

        await db.Set<ShiftSoftware.ShiftIdentity.Data.Entities.UserLog>()
            .Where(x => x.UserID == fixture.UserID)
            .ExecuteDeleteAsync();

        if (lastSeen is null)
        {
            return;
        }

        var user = await db.Users.SingleAsync(x => x.ID == fixture.UserID);

        user.UserLog = new() { LastSeen = lastSeen.Value };

        await db.SaveChangesAsync();
    }

    private async Task<DateTimeOffset?> ReadLastSeenAsync()
    {
        await using var db = fixture.CreateContext();

        var user = await db.Users
            .Include(x => x.UserLog)
            .SingleAsync(x => x.ID == fixture.UserID);

        return user.UserLog?.LastSeen;
    }

    private async Task<AuthenticationOperation> ReadOperationAsync(Guid id)
    {
        await using var db = fixture.CreateContext();

        return await db.Set<AuthenticationOperation>().SingleAsync(x => x.ID == id);
    }

    private static Task<HttpResponseMessage> PostCreateAsync(
        HttpClient client,
        string? access,
        string verifier,
        string appId = Target,
        string? returnUrl = ReturnUrl,
        string? challenge = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/identity/v2/app-code");

        if (access is not null)
        {
            request.Headers.Authorization = new("Bearer", access);
        }

        request.Content = JsonContent.Create(new CreateAppCodeRequest(
            appId,
            challenge ?? HashService.SHA512GenerateHash(verifier),
            returnUrl));

        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> PostExchangeAsync(HttpClient client, Guid code, string verifier, string appId = Target) =>
        client.PostAsJsonAsync("/api/identity/v2/app-code/token", new ExchangeAppCodeRequest(appId, code, verifier));

    private static Task<HttpResponseMessage> PostRefreshAsync(HttpClient client, string refreshToken) =>
        client.PostAsJsonAsync("/api/identity/v2/refresh", new RenewSessionRequest(refreshToken));

    private static Task<HttpResponseMessage> PostDeployedCreateAsync(HttpClient client, string access, string verifier)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/Auth/AuthCode");

        request.Headers.Authorization = new("Bearer", access);
        request.Content = JsonContent.Create(new GenerateAuthCodeDTO
        {
            AppId = Target,
            ReturnUrl = ReturnUrl,
            CodeChallenge = HashService.SHA512GenerateHash(verifier),
        });

        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> PostDeployedExchangeAsync(
        HttpClient client,
        Guid code,
        string verifier,
        string appId = Target)
    {
        var body = new GenerateExternalTokenWithAppIdOnlyDTO
        {
            AppId = appId,
            AuthCode = code,
            CodeVerifier = verifier,
        };

        return client.PostAsJsonAsync("/api/Auth/TokenWithAppIdOnly", body);
    }

    private static Task<HttpResponseMessage> PostDeployedRefreshAsync(HttpClient client, string refreshToken) =>
        client.PostAsJsonAsync("/api/Auth/Refresh", new { RefreshToken = refreshToken });

    // Reads a v2 answer of the expected kind and status, and disposes the response.
    private static async Task<T> ExpectAsync<T>(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
        where T : AuthOutcome
    {
        using (response)
        {
            Assert.Equal(status, response.StatusCode);

            return Assert.IsType<T>(await response.Content.ReadFromJsonAsync<AuthOutcome>());
        }
    }

    // A refusal with its code and the status AdmissionEndpoints.Result gives it, or a challenge for the step the user
    // owes (200, with no handle: the step is taken at Identity). Never a session or a code.
    private static async Task AssertNotIssuedAsync(HttpResponseMessage response, string kind, string reason)
    {
        if (kind == "challenge")
        {
            var challenge = await ExpectAsync<ChallengeRequired>(response);

            Assert.Equal(reason, challenge.Challenge.Step.ToString());
            Assert.Null(challenge.Challenge.Handle);

            return;
        }

        var status = reason == nameof(AuthenticationFailure.StaleOperation) ? HttpStatusCode.Conflict : HttpStatusCode.BadRequest;
        var refused = await ExpectAsync<AuthenticationRefused>(response, status);

        Assert.Equal(reason, refused.Code.ToString());
    }

    private static async Task<T> DeployedEntityAsync<T>(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            return (await response.Content.ReadFromJsonAsync<ShiftEntityResponse<T>>())!.Entity!;
        }
    }

    private static void AssertAppSession(TokenDTO session, string binding)
    {
        Assert.Equal(Target, Assert.Single(Read(session.Token).Audiences));

        foreach (var token in new[] { session.Token, session.RefreshToken })
        {
            Assert.Equal("true", Claim(token, "shift_external"));
            Assert.Equal(Target, Claim(token, "shift_client"));
            Assert.Equal(Target, Claim(token, "shift_resource"));
            Assert.Equal(binding, Claim(token, "shift_app"));
        }

        Assert.Contains(Read(session.Token).Claims, x => x.Type == ShiftIdentityClaims.ExternalToken && x.Value == "true");
    }

    private static void AssertCarried(TokenDTO from, TokenDTO to)
    {
        foreach (var token in new[] { to.Token, to.RefreshToken })
        {
            foreach (var claim in CarriedClaims)
            {
                Assert.Equal(Claim(from.Token, claim), Claim(token, claim));
            }
        }
    }

    private static void AssertSameSession(TokenDTO deployed, TokenDTO v2)
    {
        Assert.Equal(Read(deployed.Token).Audiences, Read(v2.Token).Audiences);

        foreach (var claim in CarriedClaims.Concat(ClientClaims))
        {
            Assert.Equal(Claim(deployed.Token, claim), Claim(v2.Token, claim));
            Assert.Equal(Claim(deployed.RefreshToken, claim), Claim(v2.RefreshToken, claim));
        }

        Assert.Equal(deployed.UserData.Username, v2.UserData.Username);
        Assert.Equal(deployed.UserData.ID, v2.UserData.ID);
    }

    private static JwtSecurityToken Read(string token) => new JwtSecurityTokenHandler().ReadJwtToken(token);

    private static string? Claim(string token, string type) =>
        Read(token).Claims.SingleOrDefault(x => x.Type == type)?.Value;
}
