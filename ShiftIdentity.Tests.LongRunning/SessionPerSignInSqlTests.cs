using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using OtpNet;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Core.Models;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using Xunit;

namespace ShiftIdentity.Tests;

/// <summary>
/// With refresh token rotation on, every way of signing in stores exactly one session row for the user, and its refresh
/// token names that row. The ways that give the device asking a new session in place of its own (turning MFA off, an
/// administrator confirmation) replace its row rather than add one. A password change or an MFA enrollment made while
/// signed in raises the security version, and its sign-in removes every row behind it, the device's old row included.
/// </summary>
[Trait("Category", "Sql"), Trait("Category", "Http")]
public sealed class SessionPerSignInSqlTests(SqlIdentityFixture fixture) : IClassFixture<SqlIdentityFixture>, IAsyncLifetime
{
    private const string Screen = "service-screen";

    private const string ProviderEmail = "provider.person@example.invalid";

    private ControlledClock clock = null!;

    public async ValueTask InitializeAsync()
    {
        // Whole seconds: an old-format refresh token carries its deadline in seconds.
        clock = new(DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        fixture.Clock = clock;

        await fixture.ResetAsync();

        fixture.RotateRefreshTokens(true);
    }

    public ValueTask DisposeAsync()
    {
        fixture.Clock = TimeProvider.System;
        fixture.Google = null;
        fixture.Microsoft = null;
        fixture.Device = null;

        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_password_login_adds_one_session()
    {
        using var host = new IdentityHttpHost(fixture);

        var session = await LoginAsync(host);

        await AssertAddedAsync(host.Client, session, []);
    }

    [Fact]
    public async Task Completing_a_login_with_MFA_adds_one_session()
    {
        await ResetAsync(mfa: true);

        using var host = new IdentityHttpHost(fixture);

        var pkce = IdentityHttpHost.Pkce();
        var challenge = Assert.IsType<ChallengeRequired>(await host.LoginAsync(fixture, pkce.Challenge)).Challenge;

        Assert.Equal(AuthenticationStep.ExistingMfa, challenge.Step);
        Assert.Empty(await SessionIDsAsync());

        var session = Assert.IsType<SessionIssued>(await host.CompleteAsync(challenge.Handle!, ActiveCode(), pkce.Verifier)).Session;

        await AssertAddedAsync(host.Client, session, []);
    }

    [Fact]
    public async Task Exchanging_an_old_format_refresh_token_adds_one_session()
    {
        using var host = new LegacyIdentityHttpHost<IdentityTestDbContext>(fixture, authority: true);

        var legacy = LegacyToken(clock.GetUtcNow().AddMinutes(20));

        using var response = await host.Client.PostAsJsonAsync("/api/Auth/Refresh", new { RefreshToken = legacy });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var session = (await response.Content.ReadFromJsonAsync<ShiftEntityResponse<TokenDTO>>())!.Entity!;

        await AssertAddedAsync(host.Client, session, []);
    }

    [Fact]
    public async Task A_password_change_required_at_login_adds_one_session()
    {
        await using (var db = fixture.CreateContext())
        {
            await db.Users
                .Where(x => x.ID == fixture.UserID)
                .ExecuteUpdateAsync(x => x.SetProperty(u => u.RequireChangePassword, true));
        }

        using var host = new IdentityHttpHost(fixture);

        var pkce = IdentityHttpHost.Pkce();
        var challenge = Assert.IsType<ChallengeRequired>(await host.LoginAsync(fixture, pkce.Challenge)).Challenge;

        Assert.Equal(AuthenticationStep.PasswordChange, challenge.Step);

        var changed = Assert.IsType<PasswordChanged>(await host.ChangePasswordAsync(
            challenge.Handle!,
            PasswordChangeSqlTests.NewPassword,
            pkce.Verifier));

        await AssertAddedAsync(host.Client, Assert.IsType<SessionIssued>(changed.Continuation).Session, []);
    }

    [Fact]
    public async Task A_password_change_while_signed_in_replaces_this_devices_session()
    {
        using var host = new IdentityHttpHost(fixture);

        var old = await LoginAsync(host);
        var before = await SessionIDsAsync();

        var pkce = IdentityHttpHost.Pkce();
        var start = Assert.IsType<ChallengeRequired>(await host.StartPasswordChangeAsync(old.Token, pkce.Challenge)).Challenge;
        var proven = Assert.IsType<ChallengeRequired>(await host.ProvePasswordAsync(
            start.Handle!,
            fixture.Password,
            pkce.Verifier)).Challenge;

        var changed = Assert.IsType<PasswordChanged>(await host.ChangePasswordAsync(
            proven.Handle!,
            PasswordChangeSqlTests.NewPassword,
            pkce.Verifier));

        await AssertReplacedAsync(host.Client, Assert.IsType<SessionIssued>(changed.Continuation).Session, old, before);
        await AssertOldTokenRefusedAsync(host, old);
    }

    [Fact]
    public async Task An_MFA_enrollment_required_at_login_adds_one_session()
    {
        await fixture.ChangeMfaPolicyAsync(mandatory: true);

        using var host = new IdentityHttpHost(fixture);

        var pkce = IdentityHttpHost.Pkce();
        var challenge = Assert.IsType<ChallengeRequired>(await host.LoginAsync(fixture, pkce.Challenge)).Challenge;

        Assert.Equal(AuthenticationStep.NewMfa, challenge.Step);

        var changed = Assert.IsType<MfaChanged>(await host.ConfirmFactorAsync(
            challenge.Handle!,
            NewFactorCode(challenge),
            pkce.Verifier));

        await AssertAddedAsync(host.Client, Assert.IsType<SessionIssued>(changed.Continuation).Session, []);
    }

    [Fact]
    public async Task An_MFA_enrollment_while_signed_in_replaces_this_devices_session()
    {
        using var host = new IdentityHttpHost(fixture);

        var old = await LoginAsync(host);
        var before = await SessionIDsAsync();

        var pkce = IdentityHttpHost.Pkce();
        var start = Assert.IsType<ChallengeRequired>(await host.StartMfaAsync(old.Token, pkce.Challenge)).Challenge;
        var setup = Assert.IsType<ChallengeRequired>(await host.MfaPasswordAsync(
            start.Handle!,
            fixture.Password,
            pkce.Verifier)).Challenge;

        var changed = Assert.IsType<MfaChanged>(await host.ConfirmFactorAsync(setup.Handle!, NewFactorCode(setup), pkce.Verifier));

        await AssertReplacedAsync(host.Client, Assert.IsType<SessionIssued>(changed.Continuation).Session, old, before);
        await AssertOldTokenRefusedAsync(host, old);
    }

    [Fact]
    public async Task Turning_off_MFA_replaces_this_devices_session()
    {
        await ResetAsync(mfa: true);

        using var host = new IdentityHttpHost(fixture);

        var pkce = IdentityHttpHost.Pkce();
        var challenge = Assert.IsType<ChallengeRequired>(await host.LoginAsync(fixture, pkce.Challenge)).Challenge;
        var old = Assert.IsType<SessionIssued>(await host.CompleteAsync(challenge.Handle!, ActiveCode(), pkce.Verifier)).Session;
        var before = await SessionIDsAsync();

        // The code the sign-in used cannot be used again.
        clock.Advance(TimeSpan.FromSeconds(30));

        var changed = Assert.IsType<MfaChanged>(await host.TurnOffMfaAsync(old.Token, ActiveCode()));

        await AssertReplacedAsync(host.Client, Assert.IsType<SessionIssued>(changed.Continuation).Session, old, before);
    }

    [Fact]
    public async Task An_administrator_confirmation_replaces_this_devices_session()
    {
        using var host = new IdentityHttpHost(fixture);

        var old = await LoginAsync(host);
        var before = await SessionIDsAsync();

        var pkce = IdentityHttpHost.Pkce();
        var challenge = Assert.IsType<ChallengeRequired>(await PostAsync(
            host,
            "admin-confirmation",
            old.Token,
            new StartPasswordChangeRequest(pkce.Challenge))).Challenge;

        var confirmed = Assert.IsType<SessionIssued>(await PostAsync(
            host,
            "admin-confirmation/password",
            old.Token,
            new AdministratorPasswordProofRequest(challenge.Handle!, fixture.Password, pkce.Verifier))).Session;

        await AssertReplacedAsync(host.Client, confirmed, old, before);
    }

    [Fact]
    public async Task Exchanging_an_app_code_adds_one_session_for_the_app_beside_the_identity_session()
    {
        using var host = new IdentityHttpHost(fixture);

        var identity = await LoginAsync(host);
        var before = await SessionIDsAsync();
        var verifier = Guid.NewGuid().ToString();

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/identity/v2/app-code")
        {
            Content = JsonContent.Create(new CreateAppCodeRequest(
                "other-client",
                HashService.SHA512GenerateHash(verifier),
                "/orders")),
        };

        request.Headers.Authorization = new("Bearer", identity.Token);

        var code = Assert.IsType<AppCodeIssued>(await IdentityHttpHost.Read(await host.Client.SendAsync(request)));

        var exchanged = Assert.IsType<SessionIssued>(await IdentityHttpHost.Read(await host.Client.PostAsJsonAsync(
            "/api/identity/v2/app-code/token",
            new ExchangeAppCodeRequest("other-client", code.Code, verifier)))).Session;

        await AssertAddedAsync(host.Client, exchanged, before);

        await using var db = fixture.CreateContext();

        Assert.Equal("other-client", await db.Set<UserSession>()
            .Where(x => x.ID == long.Parse(SessionOf(exchanged.RefreshToken)!))
            .Select(x => x.ClientID)
            .SingleAsync());
    }

    [Fact]
    public async Task An_approved_device_code_adds_one_session()
    {
        fixture.Device = new(
            new Dictionary<string, string>
            {
                [Screen] = "Service Screen",
            },
            "https://identity.invalid/Identity/device");

        await fixture.AllowDeviceSignInAsync();

        using var host = new IdentityHttpHost(fixture);

        var started = Assert.IsType<DeviceAuthorizationStarted>(await IdentityHttpHost.Read(await host.Client.PostAsJsonAsync(
            "/api/identity/v2/device/authorize",
            new StartDeviceAuthorizationRequest(Screen))));

        Assert.IsType<DeviceAuthorizationView>(await IdentityHttpHost.Read(await host.Client.PostAsJsonAsync(
            "/api/identity/v2/device/approve",
            new ApproveDeviceRequest(started.UserCode, fixture.Username, fixture.Password))));

        Assert.Empty(await SessionIDsAsync());

        var session = Assert.IsType<SessionIssued>(await IdentityHttpHost.Read(await host.Client.PostAsJsonAsync(
            "/api/identity/v2/device/token",
            new DeviceTokenRequest(started.DeviceCode)))).Session;

        await AssertAddedAsync(host.Client, session, []);
    }

    [Theory]
    [InlineData("google")]
    [InlineData("microsoft")]
    public async Task A_provider_sign_in_adds_one_session(string provider)
    {
        await SetEmailAsync(ProviderEmail);

        var tokens = new ProviderSignInSqlTests.FakeProvider();

        if (provider == "google")
        {
            tokens.Identity = new(GoogleLogin.Issuer, "109876543210987654321", ProviderEmail, true, true);

            fixture.Google = new GoogleSignIn(
                new GoogleSignInSettings
                {
                    Enabled = true,
                    ClientId = "test.apps.googleusercontent.com",
                    ClientSecret = "test",
                },
                "https://identity.example.invalid",
                tokens);
        }
        else
        {
            tokens.Identity = new(Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"), ProviderEmail, true, false);

            fixture.Microsoft = new MicrosoftSignIn(
                new MicrosoftSignInSettings
                {
                    Enabled = true,
                    ClientId = Guid.NewGuid().ToString(),
                    ClientSecret = "test",
                },
                "https://identity.example.invalid",
                tokens);
        }

        using var host = new IdentityHttpHost(fixture);

        var session = await ProviderSignInAsync(host, provider, tokens);

        await AssertAddedAsync(host.Client, session, []);
    }

    // A sign-in that issued a new session: one row more than before, every earlier row kept, and the new row is the one
    // the refresh token names. The token then refreshes.
    private async Task AssertAddedAsync(HttpClient client, TokenDTO session, IReadOnlyList<long> before)
    {
        var sessionID = SessionIDOf(session);
        var after = await SessionIDsAsync();

        Assert.Equal(before.Count + 1, after.Count);
        Assert.Equal(before.Append(sessionID).Order(), after.Order());

        await AssertRefreshesAsync(client, session);
    }

    // A sign-in that gave the device asking a new session in place of its own: as many rows as before, the old row gone,
    // and the new row the one the refresh token names. The token then refreshes.
    private async Task AssertReplacedAsync(HttpClient client, TokenDTO session, TokenDTO replaced, IReadOnlyList<long> before)
    {
        var sessionID = SessionIDOf(session);
        var replacedID = SessionIDOf(replaced);
        var after = await SessionIDsAsync();

        Assert.NotEqual(replacedID, sessionID);
        Assert.Contains(replacedID, before);
        Assert.Equal(before.Count, after.Count);
        Assert.Equal(before.Where(x => x != replacedID).Append(sessionID).Order(), after.Order());

        await AssertRefreshesAsync(client, session);
    }

    // The device's old token after its session was removed: its session is not found.
    private static async Task AssertOldTokenRefusedAsync(IdentityHttpHost host, TokenDTO old)
    {
        var refused = Assert.IsType<AuthenticationRefused>(await host.RefreshAsync(old.RefreshToken));

        Assert.Equal(AuthenticationFailure.InvalidGrant, refused.Code);
    }

    private static async Task AssertRefreshesAsync(HttpClient client, TokenDTO session)
    {
        var renewed = Assert.IsType<SessionIssued>(await IdentityHttpHost.Read(await client.PostAsJsonAsync(
            "/api/identity/v2/refresh",
            new RenewSessionRequest(session.RefreshToken)))).Session;

        Assert.Equal(SessionOf(session.RefreshToken), SessionOf(renewed.RefreshToken));
    }

    private static long SessionIDOf(TokenDTO session)
    {
        var sessionID = SessionOf(session.RefreshToken);

        Assert.NotNull(sessionID);

        return long.Parse(sessionID);
    }

    private static string? SessionOf(string refreshToken) =>
        new JwtSecurityTokenHandler().ReadJwtToken(refreshToken).Claims.SingleOrDefault(x => x.Type == "sid")?.Value;

    private async Task<IReadOnlyList<long>> SessionIDsAsync()
    {
        await using var db = fixture.CreateContext();

        return await db.Set<UserSession>()
            .IgnoreQueryFilters()
            .Where(x => x.AccountID == fixture.UserID)
            .Select(x => x.ID)
            .ToListAsync();
    }

    // ResetAsync turns rotation off: it goes on again after.
    private async Task ResetAsync(bool mfa)
    {
        await fixture.ResetAsync(mfa);

        fixture.RotateRefreshTokens(true);
    }

    private async Task<TokenDTO> LoginAsync(IdentityHttpHost host) =>
        Assert.IsType<SessionIssued>(await host.LoginAsync(fixture, IdentityHttpHost.Pkce().Challenge)).Session;

    private string ActiveCode() => new Totp(fixture.FactorSecret).ComputeTotp(clock.GetUtcNow().UtcDateTime);

    private string NewFactorCode(AuthenticationChallenge setup) =>
        new Totp(Base32Encoding.ToBytes(setup.NewAuthenticator!.Secret)).ComputeTotp(clock.GetUtcNow().UtcDateTime);

    private static async Task<AuthOutcome> PostAsync<T>(IdentityHttpHost host, string route, string access, T body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/identity/v2/" + route)
        {
            Content = JsonContent.Create(body),
        };

        request.Headers.Authorization = new("Bearer", access);

        return await IdentityHttpHost.Read(await host.Client.SendAsync(request));
    }

    // An old-format refresh token, as the deployed authority signed it, for the fixture user.
    private string LegacyToken(DateTimeOffset expires)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(fixture.LegacyRefreshKey));

        var jwt = new JwtSecurityToken(
            "https://legacy.invalid",
            "legacy-refresh",
            [new Claim(ClaimTypes.NameIdentifier, fixture.UserID.ToString())],
            null,
            expires.UtcDateTime,
            new SigningCredentials(key, SecurityAlgorithms.HmacSha512Signature));

        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    private async Task SetEmailAsync(string email)
    {
        await using var db = fixture.CreateContext();

        await db.Users
            .Where(x => x.ID == fixture.UserID)
            .ExecuteUpdateAsync(x => x
                .SetProperty(u => u.Email, email)
                .SetProperty(u => u.EmailVerified, false));

        await db.Set<UserSecurityState>()
            .Where(x => x.UserID == fixture.UserID)
            .ExecuteUpdateAsync(x => x.SetProperty(s => s.EmailLookupKey, RecoveryContact.Key(email)));
    }

    // Starts the provider sign-in, answers the provider's return with the fake token endpoint, and completes it.
    private static async Task<TokenDTO> ProviderSignInAsync(
        IdentityHttpHost host,
        string provider,
        ProviderSignInSqlTests.FakeProvider tokens)
    {
        var pkce = IdentityHttpHost.Pkce();

        var redirect = Assert.IsType<ProviderRedirect>(await IdentityHttpHost.Read(await host.Client.PostAsJsonAsync(
            $"/api/identity/v2/providers/{provider}/start",
            new StartProviderSignInRequest(pkce.Challenge))));

        var query = QueryHelpers.ParseQuery(new Uri(redirect.Url).Query);

        tokens.Expect(query["nonce"]!, query["code_challenge"]!, query["redirect_uri"]!);

        using var response = await host.Client.GetAsync(
            $"/api/identity/v2/providers/{provider}/callback?code=synthetic-code&state=" + Uri.EscapeDataString(query["state"]!));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        var location = response.Headers.Location!.ToString();
        var marker = $"#{provider}=";

        Assert.Contains(marker, location);

        var handle = Uri.UnescapeDataString(location[(location.IndexOf(marker, StringComparison.Ordinal) + marker.Length)..]);

        return Assert.IsType<SessionIssued>(await IdentityHttpHost.Read(await host.Client.PostAsJsonAsync(
            $"/api/identity/v2/providers/{provider}/complete",
            new CompleteProviderSignInRequest(handle, pkce.Verifier)))).Session;
    }
}
