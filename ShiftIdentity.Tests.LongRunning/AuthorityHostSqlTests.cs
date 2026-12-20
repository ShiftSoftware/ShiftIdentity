using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using OtpNet;
using ShiftIdentity.Tests.Infrastructure;
using ShiftIdentity.Tests.Sqlite;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.Models;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using ShiftSoftware.ShiftIdentity.Data.Services;
using Xunit;

namespace ShiftIdentity.Tests;

/// <summary>
/// The authority as a host enables it: through <c>ShiftIdentityConfiguration.Authority</c> and the public dashboard
/// registration alone, with its hosted startup running for real on the fixture's database.
/// </summary>
[Trait("Category", "Sql"), Trait("Category", "Http")]
public sealed class AuthorityHostSqlTests(SqlIdentityFixture fixture) : IClassFixture<SqlIdentityFixture>, IAsyncLifetime
{
    public async ValueTask InitializeAsync()
    {
        await fixture.ResetAsync();
        await using var db = fixture.CreateContext();
        await db.Apps.IgnoreQueryFilters().Where(x => x.AppId == ConfiguredIdentityHttpHost<IdentityTestDbContext>.ClientId).ExecuteDeleteAsync();
    }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static async Task<JsonElement> LoginAsync(HttpClient client, string username, string password)
    {
        using var response = await client.PostAsJsonAsync("api/identity/v2/login", new PasswordLoginRequest(username, password, IdentityHttpHost.Pkce().Challenge));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Prop(await response.Content.ReadFromJsonAsync<JsonElement>(), "Session");
    }

    // The response is read case-insensitively, as the template's own tests read it.
    private static JsonElement Prop(JsonElement element, string name) =>
        element.EnumerateObject().First(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

    private static string Claim(string token, string name) => new JsonWebToken(token).GetPayloadValue<string>(name);

    [Fact]
    public async Task Startup_readies_the_client_row_and_the_login_issues_a_v2_session_the_host_accepts()
    {
        using var host = new ConfiguredIdentityHttpHost<IdentityTestDbContext>(fixture);
        await using (var db = fixture.CreateContext())
        {
            var app = await db.Apps.SingleAsync(x => x.AppId == ConfiguredIdentityHttpHost<IdentityTestDbContext>.ClientId);
            Assert.Equal("Configured identity host", app.DisplayName);
            Assert.Equal(1, (await db.Set<AuthenticationPolicyState>().SingleAsync()).Revision);
        }
        var session = await LoginAsync(host.Client, fixture.Username, fixture.Password);
        var access = Prop(session, "Token").GetString()!;
        Assert.Equal("2", Claim(access, "shift_schema"));
        Assert.Equal(ConfiguredIdentityHttpHost<IdentityTestDbContext>.ClientId, Claim(access, "shift_client"));
        Assert.Equal("configured-api", Claim(access, "shift_resource"));
        Assert.Equal(fixture.Options.Issuer, Claim(access, "iss"));
        // The host's own bearer (the deployed AddShiftIdentity registration) accepts the session on a deployed route.
        host.Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access);
        using (var profile = await host.Client.GetAsync("api/UserManager/UserData"))
        {
            Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
            Assert.Equal(fixture.Username, Prop(Prop(await profile.Content.ReadFromJsonAsync<JsonElement>(), "Entity"), "Username").GetString());
        }
        // And the authority's own routes are mapped by the dashboard mapping.
        using var status = await host.Client.GetAsync("api/identity/v2/mfa");
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        Assert.Equal("authenticatorStatus", (await status.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("kind").GetString());
        // The deployed refresh renews it through the authority.
        using var renewed = await host.Client.PostAsJsonAsync("api/Auth/Refresh", new { RefreshToken = Prop(session, "RefreshToken").GetString() });
        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
        await using var audit = fixture.CreateContext();
        Assert.Contains(await audit.Set<AuthenticationAuditEvent>().Select(x => x.Outcome).ToListAsync(), x => x == "SessionIssued");
    }

    [Fact]
    public async Task Startup_creates_the_policy_row_from_configuration_when_it_is_missing()
    {
        await using (var db = fixture.CreateContext())
            await db.Set<AuthenticationPolicyState>().ExecuteDeleteAsync();
        using var host = new ConfiguredIdentityHttpHost<IdentityTestDbContext>(fixture, c => { c.MfaSettings.Mandatory = true; c.Authority.RequireVerifiedEmail = true; });
        await using var check = fixture.CreateContext();
        var policy = await check.Set<AuthenticationPolicyState>().SingleAsync();
        Assert.Equal(1, policy.Revision);
        Assert.True(policy.MfaEnabled); Assert.True(policy.MfaMandatory); Assert.True(policy.RequireVerifiedEmail);
    }

    [Fact]
    public async Task A_policy_change_advances_the_revision_at_the_next_start_and_ends_sessions_bound_to_the_old_one()
    {
        string refresh;
        using (var first = new ConfiguredIdentityHttpHost<IdentityTestDbContext>(fixture))
            refresh = Prop(await LoginAsync(first.Client, fixture.Username, fixture.Password), "RefreshToken").GetString()!;
        using (var second = new ConfiguredIdentityHttpHost<IdentityTestDbContext>(fixture, c => c.Authority.RequireVerifiedEmail = true))
        {
            await using (var db = fixture.CreateContext())
            {
                var policy = await db.Set<AuthenticationPolicyState>().SingleAsync();
                Assert.Equal(2, policy.Revision); Assert.True(policy.RequireVerifiedEmail);
            }
            using var renewed = await second.Client.PostAsJsonAsync("api/Auth/Refresh", new { RefreshToken = refresh });
            Assert.Equal(HttpStatusCode.BadRequest, renewed.StatusCode);
            // A fresh login is issued under the new revision.
            var session = await LoginAsync(second.Client, fixture.Username, fixture.Password);
            Assert.Equal("2", Claim(Prop(session, "Token").GetString()!, "shift_policy"));
        }
        // The same configuration again changes nothing.
        using var third = new ConfiguredIdentityHttpHost<IdentityTestDbContext>(fixture, c => c.Authority.RequireVerifiedEmail = true);
        await using var again = fixture.CreateContext();
        Assert.Equal(2, (await again.Set<AuthenticationPolicyState>().SingleAsync()).Revision);
        Assert.Equal(1, await again.Apps.IgnoreQueryFilters().CountAsync(x => x.AppId == ConfiguredIdentityHttpHost<IdentityTestDbContext>.ClientId));
    }

    [Fact]
    public async Task Users_that_existed_before_the_authority_get_their_security_row_at_startup_and_a_later_legacy_insert_is_refused_until_expanded()
    {
        var hash = HashService.GenerateHash(fixture.Password);
        long before;
        await using (var db = fixture.CreateContext())
            before = (await InsertLegacyUserAsync(db, "legacy-before", "before@example.invalid", verified: true, hash)).ID;
        using var host = new ConfiguredIdentityHttpHost<IdentityTestDbContext>(fixture);
        await using var users = fixture.CreateContext();
        // Startup created the row: version 1, lookup keys from the saved identifiers, the verified saved address
        // attested as legacy recovery data.
        var state = await users.Set<UserSecurityState>().AsNoTracking().SingleAsync(x => x.UserID == before);
        Assert.Equal(1, state.SecurityVersion); Assert.Equal(1, state.FactorGeneration);
        Assert.Equal("BEFORE@EXAMPLE.INVALID", state.EmailLookupKey);
        Assert.Equal(RecoveryEmailProvenance.VerifiedLegacyMigration, state.RecoveryEmailProvenance);
        Assert.Equal("before@example.invalid", state.RecoveryEmail);
        // A user a legacy path inserts after startup (direct SQL here): the admission refuses instead of defaulting a row.
        var user = await InsertLegacyUserAsync(users, "legacy-after", "after@example.invalid", verified: false, hash);
        using (var refused = await host.Client.PostAsJsonAsync("api/identity/v2/login", new PasswordLoginRequest(user.Username, fixture.Password, IdentityHttpHost.Pkce().Challenge)))
            Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.False(await users.Set<UserSecurityState>().AnyAsync(x => x.UserID == user.ID));
        // The expansion the built-in seed and the live-data sync run (and the next start would run) creates the row.
        Assert.Equal(1, await UserSecurityExpansion.ExpandMissingAsync(users));
        Assert.Equal(0, await UserSecurityExpansion.ExpandMissingAsync(users));
        var session = await LoginAsync(host.Client, user.Username, fixture.Password);
        Assert.Equal("2", Claim(Prop(session, "Token").GetString()!, "shift_schema"));
        var created = await users.Set<UserSecurityState>().AsNoTracking().SingleAsync(x => x.UserID == user.ID);
        Assert.Equal(1, created.SecurityVersion);
        Assert.Equal(user.Username.ToUpperInvariant(), created.UsernameLookupKey);
        Assert.Equal("AFTER@EXAMPLE.INVALID", created.EmailLookupKey);
        // An unverified saved address is not recovery data.
        Assert.Equal(RecoveryEmailProvenance.Unknown, created.RecoveryEmailProvenance);
        Assert.Null(created.RecoveryEmail);
    }

    [Fact]
    public async Task A_host_that_maps_identity_as_temporal_tables_copies_factors_at_startup_and_admits_logins()
    {
        // The template's DbContext maps the identity entities as temporal tables (UseTemporal), whose period columns
        // are hidden and therefore absent from a SELECT *: the store's hinted reads must name their columns.
        await using var temporal = new SqlIdentityFixture { Temporal = true, SeedLegacyFactorBeforeExpansion = true };
        await temporal.InitializeAsync();
        await using var db = temporal.CreateContext();
        Assert.True(db.Model.FindEntityType(typeof(App))!.IsTemporal());
        Assert.True(db.Model.FindEntityType(typeof(User))!.IsTemporal());
        Assert.Null((await db.Set<UserSecurityState>().AsNoTracking().SingleAsync(x => x.UserID == temporal.UserID)).ProtectedTotpSecret);
        using var host = new ConfiguredIdentityHttpHost<TemporalIdentityTestDbContext>(temporal);
        // The startup visitor read the user through the hinted query and copied its factor.
        Assert.NotNull((await db.Set<UserSecurityState>().AsNoTracking().SingleAsync(x => x.UserID == temporal.UserID)).ProtectedTotpSecret);
        // The login admits through the hinted policy, client and state reads; with an enrolled factor it
        // answers with the MFA step, not a refusal.
        using var response = await host.Client.PostAsJsonAsync("api/identity/v2/login", new PasswordLoginRequest(temporal.Username, temporal.Password, IdentityHttpHost.Pkce().Challenge));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(await db.Set<AuthenticationAuditEvent>().Select(x => x.Outcome).ToListAsync(), x => x == "LoginChallenge");
    }

    private async Task<User> InsertLegacyUserAsync(ShiftSoftware.ShiftIdentity.Data.ShiftIdentityDbContext db, string prefix, string email, bool verified, HashModel hash)
    {
        var template = await db.Users.AsNoTracking().SingleAsync(x => x.ID == fixture.UserID);
        var user = new User
        {
            Username = prefix + "-" + Guid.NewGuid().ToString("N")[..8], FullName = "Legacy Insert", IsActive = true,
            Email = email, EmailVerified = verified, PasswordHash = hash.PasswordHash, Salt = hash.Salt,
            CompanyID = template.CompanyID, CompanyBranchID = template.CompanyBranchID, CountryID = template.CountryID, RegionID = template.RegionID
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return user;
    }

    [Fact]
    public async Task A_host_that_leaves_the_authority_off_keeps_the_previous_issuer_and_maps_no_v2_route()
    {
        using var host = new ConfiguredIdentityHttpHost<IdentityTestDbContext>(fixture, enabled: false);
        using (var scope = host.Services.CreateScope())
            Assert.Null(scope.ServiceProvider.GetService<IUserAccountAuthority>());
        using (var v2 = await host.Client.PostAsJsonAsync("api/identity/v2/login", new PasswordLoginRequest(fixture.Username, fixture.Password, "challenge")))
            Assert.Equal(HttpStatusCode.NotFound, v2.StatusCode);
        using (var removed = await host.Client.PostAsJsonAsync("api/Auth/Login", new { Username = fixture.Username, Password = fixture.Password }))
            Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
        // The direct issuer stays for a caller without the authority, such as an Azure Functions login.
        using var signIn = host.Services.CreateScope();
        var result = await signIn.ServiceProvider.GetRequiredService<ShiftSoftware.ShiftIdentity.AspNetCore.Services.AuthService>()
            .LoginAsync(new ShiftSoftware.ShiftIdentity.Core.DTOs.LoginDTO { Username = fixture.Username, Password = fixture.Password });
        var token = new JsonWebToken(result.Token!.Token);
        Assert.False(token.TryGetPayloadValue<string>("shift_schema", out _));
        await using var db = fixture.CreateContext();
        Assert.False(await db.Apps.IgnoreQueryFilters().AnyAsync(x => x.AppId == ConfiguredIdentityHttpHost<IdentityTestDbContext>.ClientId));
        Assert.Empty(await db.Set<AuthenticationAuditEvent>().ToListAsync());
    }

    // Neither pair is the default (10 in 15 minutes), so each shows that the host's own numbers lock and unlock.
    [Theory]
    [InlineData(3, 2)]
    [InlineData(12, 30)]
    public async Task The_hosts_lockout_settings_lock_the_account_and_unlock_it(int attempts, int minutes)
    {
        var clock = new ControlledClock(DateTimeOffset.UtcNow);
        fixture.Clock = clock;
        try
        {
            using var host = new ConfiguredIdentityHttpHost<IdentityTestDbContext>(fixture,
                c => { c.Security.LoginAttemptsForLockDown = attempts; c.Security.LockDownInMinutes = minutes; });

            Assert.Equal(AuthenticationFailure.InvalidProof, await RefusalAsync(host.Client, "wrong"));
            // The minutes count from the first wrong attempt, so the later ones do not extend them.
            clock.Advance(TimeSpan.FromMinutes(minutes) - TimeSpan.FromSeconds(30));
            for (var attempt = 2; attempt <= attempts; attempt++)
                Assert.Equal(AuthenticationFailure.InvalidProof, await RefusalAsync(host.Client, "wrong"));

            Assert.Equal(AuthenticationFailure.AttemptsExhausted, await RefusalAsync(host.Client, fixture.Password));
            clock.Advance(TimeSpan.FromSeconds(29));
            Assert.Equal(AuthenticationFailure.AttemptsExhausted, await RefusalAsync(host.Client, fixture.Password));
            clock.Advance(TimeSpan.FromSeconds(1));
            await LoginAsync(host.Client, fixture.Username, fixture.Password);
        }
        finally { fixture.Clock = TimeProvider.System; }
    }

    // Below the five wrong tries that one sign-in allows, so it is the host's limit that refuses the right code.
    [Fact]
    public async Task The_hosts_lockout_settings_cover_authenticator_codes_too()
    {
        var clock = new ControlledClock(DateTimeOffset.UtcNow);
        fixture.Clock = clock;
        try
        {
            await fixture.ResetAsync(true);
            using var host = new ConfiguredIdentityHttpHost<IdentityTestDbContext>(fixture,
                c => { c.Security.LoginAttemptsForLockDown = 3; c.Security.LockDownInMinutes = 2; });
            var pkce = IdentityHttpHost.Pkce();
            var challenge = Assert.IsType<ChallengeRequired>(await IdentityHttpHost.Read(await host.Client.PostAsJsonAsync(
                "api/identity/v2/login", new PasswordLoginRequest(fixture.Username, fixture.Password, pkce.Challenge)))).Challenge;

            for (var attempt = 1; attempt <= 3; attempt++)
                Assert.Equal(AuthenticationFailure.InvalidProof, await RefusedCodeAsync(WrongCode(clock)));
            Assert.Equal(AuthenticationFailure.AttemptsExhausted, await RefusedCodeAsync(CurrentCode(clock)));

            async Task<AuthenticationFailure> RefusedCodeAsync(string code) => Assert.IsType<AuthenticationRefused>(
                await SendCodeAsync(host.Client, "login/mfa", new("Operation", challenge.Handle), new CompleteMfaRequest(code, pkce.Verifier))).Code;
        }
        finally { fixture.Clock = TimeProvider.System; }
    }

    // Turning MFA off has no limit of its own behind the account's, so the host's setting is all that stops a guess.
    [Fact]
    public async Task The_hosts_lockout_settings_cover_the_code_that_turns_MFA_off()
    {
        var clock = new ControlledClock(DateTimeOffset.UtcNow);
        fixture.Clock = clock;
        try
        {
            await fixture.ResetAsync(true);
            using var host = new ConfiguredIdentityHttpHost<IdentityTestDbContext>(fixture,
                c => { c.Security.LoginAttemptsForLockDown = 3; c.Security.LockDownInMinutes = 2; });
            var pkce = IdentityHttpHost.Pkce();
            var challenge = Assert.IsType<ChallengeRequired>(await IdentityHttpHost.Read(await host.Client.PostAsJsonAsync(
                "api/identity/v2/login", new PasswordLoginRequest(fixture.Username, fixture.Password, pkce.Challenge)))).Challenge;
            var session = Assert.IsType<SessionIssued>(await SendCodeAsync(host.Client, "login/mfa",
                new("Operation", challenge.Handle), new CompleteMfaRequest(CurrentCode(clock), pkce.Verifier))).Session;
            // An accepted code is used up, so the next correct one comes from the next 30 seconds.
            clock.Advance(TimeSpan.FromSeconds(30));

            for (var attempt = 1; attempt <= 3; attempt++)
                Assert.Equal(AuthenticationFailure.InvalidProof, await RefusedAsync(WrongCode(clock)));
            Assert.Equal(AuthenticationFailure.AttemptsExhausted, await RefusedAsync(CurrentCode(clock)));

            async Task<AuthenticationFailure> RefusedAsync(string code) => Assert.IsType<AuthenticationRefused>(
                await SendCodeAsync(host.Client, "mfa/turn-off", new("Bearer", session.Token), new TurnOffMfaRequest(code))).Code;
        }
        finally { fixture.Clock = TimeProvider.System; }
    }

    private string CurrentCode(TimeProvider clock) => new Totp(fixture.FactorSecret).ComputeTotp(clock.GetUtcNow().UtcDateTime);

    private string WrongCode(TimeProvider clock)
    {
        var totp = new Totp(fixture.FactorSecret);

        return Enumerable.Range(0, 1_000_000).Select(x => x.ToString("D6"))
            .First(x => !totp.VerifyTotp(clock.GetUtcNow().UtcDateTime, x, out _, new VerificationWindow(1, 1)));
    }

    private static async Task<AuthOutcome> SendCodeAsync<T>(HttpClient client, string route, AuthenticationHeaderValue authorization, T body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/identity/v2/" + route);
        request.Headers.Authorization = authorization;
        request.Content = JsonContent.Create(body);

        return await IdentityHttpHost.Read(await client.SendAsync(request));
    }

    [Fact]
    public void Startup_logs_the_lockout_in_effect()
    {
        var log = new LogSink();
        using var host = new ConfiguredIdentityHttpHost<IdentityTestDbContext>(fixture,
            c => { c.Security.LoginAttemptsForLockDown = 5; c.Security.LockDownInMinutes = 0; },
            configureServices: services => services.AddSingleton<ILoggerProvider>(log));

        var limit = Assert.Single(log.Entries, x => x.Message.StartsWith("An account takes"));
        Assert.Equal(LogLevel.Information, limit.Level);
        Assert.StartsWith("An account takes 5 wrong passwords or codes in 15 minutes", limit.Message);
    }

    private async Task<AuthenticationFailure> RefusalAsync(HttpClient client, string password) =>
        Assert.IsType<AuthenticationRefused>(await IdentityHttpHost.Read(await client.PostAsJsonAsync("api/identity/v2/login",
            new PasswordLoginRequest(fixture.Username, password, IdentityHttpHost.Pkce().Challenge)))).Code;

    [Fact]
    public async Task A_pending_migration_stops_startup_with_guidance()
    {
        await using var pending = new SqlIdentityFixture();
        await pending.InitializeAsync();
        await using (var db = pending.CreateContext())
            await db.Database.ExecuteSqlRawAsync("DROP TABLE [ShiftIdentity].[AuthenticationPolicyStates]");
        var error = Assert.Throws<InvalidOperationException>(() => new ConfiguredIdentityHttpHost<IdentityTestDbContext>(pending));
        Assert.Contains("migration", error.Message);
    }
}
