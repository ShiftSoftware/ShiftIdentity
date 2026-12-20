using System.Data.Common;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftEntity.Model.Dtos;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Core.DTOs.User;
using ShiftSoftware.ShiftIdentity.Core.ValidatorsAndFormatters;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using Xunit;

namespace ShiftIdentity.Tests;

/// <summary>
/// The legacy administrator writers on the staged v2 boundary: the production api/IdentityUser save and delete,
/// AssignRandomPasswords, VerifyPhones and import, all through the real dashboard registration with the staged
/// authority registered on the same scoped context. Every security-relevant change is admitted in the save
/// transaction, increments the target's SecurityVersion once, ends its v2 sessions and is audited with the operator.
/// </summary>
[Trait("Category", "Sql"), Trait("Category", "Http")]
public sealed class UserFormAuthoritySqlTests(SqlIdentityFixture fixture) : IClassFixture<SqlIdentityFixture>, IAsyncLifetime
{
    private const string AdminName = "synthetic-authority-admin";
    // Users read/write/delete for the routes, plus wildcard data-level access on every dimension the User row carries.
    private const string AdminTree = "{\"ShiftIdentityActions\":{\"Users\":[\"r\",\"w\",\"d\"],\"AccessTrees\":[\"r\"],\"DataLevelAccess\":{\"Countries\":[\"r\",\"w\",\"d\"],\"Regions\":[\"r\",\"w\",\"d\"],\"Companies\":[\"r\",\"w\",\"d\"],\"Branches\":[\"r\",\"w\",\"d\"]}}}";
    private const string ReadOnlyTree = "{\"ShiftIdentityActions\":{\"Users\":[\"r\"]}}";
    private const string Password = "Form chosen phrase 61!";
    private const string OtherPassword = "Another chosen phrase 62!";
    // Unique valid mobile numbers per test: the class shares one database, and phones are unique across users.
    private static string Phone => "+96477" + Random.Shared.Next(10000000, 99999999).ToString(System.Globalization.CultureInfo.InvariantCulture);
    private string branchID = "";
    private long adminID;
    private ControlledClock clock = null!;

    public async ValueTask InitializeAsync()
    {
        clock = new(DateTimeOffset.UtcNow); fixture.Clock = clock;
        await fixture.ResetAsync();
        await using var db = fixture.CreateContext();
        var template = await db.Users.AsNoTracking().SingleAsync(x => x.ID == fixture.UserID);
        branchID = template.CompanyBranchID!.Value.ToString();
        adminID = await db.Users.IgnoreQueryFilters().Where(x => x.Username == AdminName).Select(x => x.ID).SingleOrDefaultAsync();
        if (adminID == 0) adminID = await fixture.CreateSyntheticUserAsync(AdminName, AdminTree);
        await db.Users.IgnoreQueryFilters().Where(x => x.ID == adminID).ExecuteUpdateAsync(x => x
            .SetProperty(u => u.IsActive, true).SetProperty(u => u.IsDeleted, false).SetProperty(u => u.AccessTree, AdminTree));
        await db.Set<UserSecurityState>().Where(x => x.UserID == adminID).ExecuteUpdateAsync(x => x
            .SetProperty(s => s.SecurityVersion, 1).SetProperty(s => s.FailedProofs, 0).SetProperty(s => s.FailureWindowStart, (DateTimeOffset?)null));
    }

    public ValueTask DisposeAsync() { fixture.Clock = TimeProvider.System; return ValueTask.CompletedTask; }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Create_stores_the_versioned_credential_records_security_state_and_delivers_through_the_staged_path(bool send, bool requireChange)
    {
        using var host = await HostAsync();
        var dto = NewUser(email: $"created-{Guid.NewGuid():N}@example.invalid", requireChange: requireChange, sendVerification: send);
        using var response = await host.Client.PostAsJsonAsync("/api/IdentityUser", dto);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var envelope = (await response.Content.ReadFromJsonAsync<ShiftEntityResponse<UserDTO>>())!;
        var id = long.Parse(envelope.Entity!.ID!);
        Assert.Equal(send ? "Requested" : null, envelope.Additional?["EmailVerification"]?.ToString());
        var (user, state) = await StateAsync(id);
        Assert.True(HashService.VerifyVersionedPassword(Password, user.Salt, user.PasswordHash));
        Assert.False(HashService.VerifyPassword(Password, user.Salt, user.PasswordHash));
        Assert.Equal(requireChange, user.RequireChangePassword);
        Assert.False(user.EmailVerified); Assert.Null(user.VerificationSASToken);
        Assert.Equal(1, state.SecurityVersion); Assert.Equal(1, state.ContactRevision);
        Assert.Equal(dto.Username.ToUpperInvariant(), state.UsernameLookupKey); Assert.Equal(dto.Email!.ToUpperInvariant(), state.EmailLookupKey);
        Assert.Equal(RecoveryEmailProvenance.TrustedAdminAssignment, state.RecoveryEmailProvenance);
        Assert.True(RecoveryContact.IsEligible(user, state));
        var audit = Assert.Single(await AuditsAsync(id, "EmailVerificationRequested", "SecurityDeliveryAccepted", "SecurityDeliveryUnconfirmed"));
        Assert.Equal(("AccountCreated", adminID, 1L), audit);
        // The legacy SAS sender is not used; the staged sink receives the link only when requested.
        Assert.Empty(host.Verifications.Sent);
        if (send)
        {
            var message = Assert.Single(Inbox.Messages);
            Assert.Equal(dto.Email, message.Destination); Assert.Equal("Verify your email", message.Subject);
        }
        else Assert.Empty(Inbox.Messages);
        var login = await LoginAsync(host, dto.Username, Password);
        if (requireChange) Assert.Equal(AuthenticationStep.PasswordChange, Assert.IsType<ChallengeRequired>(login).Challenge.Step);
        else Assert.IsType<SessionIssued>(login);
    }

    /// <summary>
    /// A user created through the form has no legacy factor: TotpSecret stays NULL, not an empty value (0x). The save
    /// reloads the user, because the repository has includes, and copies the fresh row onto the tracked one. That copy
    /// used to turn NULL into an empty array, a later save in the same request stored it, and the next start of the
    /// authority stopped in the factor migration. Here the migration has nothing to visit, and a start runs cleanly.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Create_stores_no_legacy_factor_so_the_factor_migration_has_nothing_to_do(bool deviceSignIn)
    {
        using var host = await HostAsync();
        var dto = NewUser(requireChange: false, sendVerification: false);
        dto.AllowDeviceSignIn = deviceSignIn;
        var id = await CreateAsync(host, dto);
        Assert.Null((await StateAsync(id)).User.TotpSecret);

        // An edit keeps it NULL as well.
        var edited = await GetAsync(host, id);
        edited.FullName = "Synthetic Form User, edited";
        await PutAsync(host, edited);
        Assert.Null((await StateAsync(id)).User.TotpSecret);

        // The factor migration does not visit the user and clears nothing.
        var visited = new List<long>();
        LegacyTotpMigrationBatch batch;
        await using (var db = fixture.CreateContext())
            batch = await new SqlIdentitySecurityStore(db).MigrateLegacyTotpBatchAsync(id - 1, 1000, (state, _) => visited.Add(state.UserID));
        Assert.DoesNotContain(id, visited);
        Assert.Equal(0, batch.Cleared);

        // The start that used to stop here runs.
        using var startup = new HostBuilder().ConfigureServices(s => IdentityHttpHost.AddAdmissionServices(s, fixture)).Build();
        await startup.StartAsync();
        await startup.StopAsync();
        Assert.Null((await StateAsync(id)).User.TotpSecret);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Update_password_increments_the_version_ends_sessions_and_forces_change_only_when_requested(bool requireChange)
    {
        using var host = await HostAsync();
        var id = await CreateAsync(host, NewUser(requireChange: false, sendVerification: false));
        var session = Assert.IsType<SessionIssued>(await LoginAsync(host, (await GetAsync(host, id)).Username, Password));
        var dto = await GetAsync(host, id);
        dto.Password = OtherPassword; dto.RequireChangeAtNextLogin = requireChange;
        await PutAsync(host, dto);
        var (user, state) = await StateAsync(id);
        Assert.Equal(2, state.SecurityVersion);
        Assert.True(HashService.VerifyVersionedPassword(OtherPassword, user.Salt, user.PasswordHash));
        Assert.Equal(requireChange, user.RequireChangePassword);
        Assert.Equal((requireChange ? "AdminPasswordSetRequiringChange" : "AdminPasswordSet", adminID, 2L), Assert.Single(await AuditsAsync(id, "AccountCreated")));
        Assert.Equal(AuthenticationFailure.StaleOperation, Assert.IsType<AuthenticationRefused>(await RefreshAsync(host, session.Session.RefreshToken)).Code);
        Assert.Equal(AuthenticationFailure.InvalidProof, Assert.IsType<AuthenticationRefused>(await LoginAsync(host, dto.Username, Password)).Code);
        var login = await LoginAsync(host, dto.Username, OtherPassword);
        if (requireChange) Assert.Equal(AuthenticationStep.PasswordChange, Assert.IsType<ChallengeRequired>(login).Challenge.Step);
        else Assert.IsType<SessionIssued>(login);
        Assert.Empty(host.Verifications.Sent); Assert.Empty(Inbox.Messages);
    }

    [Fact]
    public async Task Update_username_renames_the_login_and_lookup_and_a_duplicate_saves_nothing()
    {
        using var host = await HostAsync();
        var id = await CreateAsync(host, NewUser(requireChange: false, sendVerification: false));
        var otherID = await CreateAsync(host, NewUser(requireChange: false, sendVerification: false));
        var otherName = (await GetAsync(host, otherID)).Username;
        var session = Assert.IsType<SessionIssued>(await LoginAsync(host, (await GetAsync(host, id)).Username, Password));
        var dto = await GetAsync(host, id);
        var previous = dto.Username;
        var renamed = "Renamed-" + Guid.NewGuid().ToString("N")[..8];
        dto.Username = "  " + renamed + "  ";
        await PutAsync(host, dto);
        var (user, state) = await StateAsync(id);
        Assert.Equal(renamed, user.Username); Assert.Equal(renamed.ToUpperInvariant(), state.UsernameLookupKey);
        Assert.True(RecoveryContact.LookupMatches(user, state));
        Assert.Equal(2, state.SecurityVersion);
        Assert.Equal(("AdminUsernameChanged", adminID, 2L), Assert.Single(await AuditsAsync(id, "AccountCreated")));
        Assert.Equal(AuthenticationFailure.StaleOperation, Assert.IsType<AuthenticationRefused>(await RefreshAsync(host, session.Session.RefreshToken)).Code);
        Assert.Equal(AuthenticationFailure.InvalidProof, Assert.IsType<AuthenticationRefused>(await LoginAsync(host, previous, Password)).Code);
        Assert.IsType<SessionIssued>(await LoginAsync(host, renamed, Password));

        // A duplicate (case-insensitive) is refused with a field message, and the ordinary edit in the same save is not kept.
        var duplicate = await GetAsync(host, id);
        duplicate.Username = otherName.ToUpperInvariant(); duplicate.FullName = "Synthetic Form User (renamed)";
        using var refused = await host.Client.PutAsJsonAsync($"/api/IdentityUser/{id}", duplicate);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var message = (await refused.Content.ReadFromJsonAsync<ShiftEntityResponse<UserDTO>>())!.Message!;
        Assert.Equal("Duplicate", message.Title); Assert.Equal(nameof(UserDTO.Username), message.For);
        var (after, afterState) = await StateAsync(id);
        Assert.Equal(renamed, after.Username); Assert.Equal("Synthetic Form User", after.FullName); Assert.Equal(2, afterState.SecurityVersion);
    }

    [Theory]
    [InlineData("changed", true)]
    [InlineData("changed", false)]
    [InlineData("failing", true)]
    [InlineData("unchanged", true)]
    [InlineData("removed", true)]
    public async Task Update_email_clears_verification_records_admin_authority_and_delivers_only_when_requested(string change, bool send)
    {
        using var host = await HostAsync();
        var saved = $"saved-{Guid.NewGuid():N}@example.invalid";
        var id = await CreateAsync(host, NewUser(email: saved, requireChange: false, sendVerification: false));
        await using (var setup = fixture.CreateContext())
            await setup.Users.Where(x => x.ID == id).ExecuteUpdateAsync(x => x.SetProperty(u => u.EmailVerified, true));
        var session = Assert.IsType<SessionIssued>(await LoginAsync(host, (await GetAsync(host, id)).Username, Password));
        Inbox.FailDeliveries = change == "failing";
        var dto = await GetAsync(host, id);
        var requested = change switch
        {
            "changed" or "failing" => $"changed-{Guid.NewGuid():N}@example.invalid",
            "removed" => null,
            _ => saved.ToUpperInvariant()
        };
        dto.Email = requested; dto.SendVerification = send;
        using var response = await host.Client.PutAsJsonAsync($"/api/IdentityUser/{id}", dto);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var envelope = (await response.Content.ReadFromJsonAsync<ShiftEntityResponse<UserDTO>>())!;
        var (user, state) = await StateAsync(id);
        Assert.Empty(host.Verifications.Sent);
        switch (change)
        {
            case "unchanged":
                Assert.Equal(saved, user.Email); Assert.True(user.EmailVerified);
                Assert.Equal(1, state.SecurityVersion); Assert.Equal(1, state.ContactRevision);
                Assert.Empty(await AuditsAsync(id, "AccountCreated")); Assert.Empty(Inbox.Messages);
                Assert.Null(envelope.Additional);
                Assert.IsType<SessionIssued>(await RefreshAsync(host, session.Session.RefreshToken));
                return;
            case "removed":
                Assert.Null(user.Email); Assert.False(user.EmailVerified); Assert.Null(state.EmailLookupKey);
                Assert.Equal(RecoveryEmailProvenance.Unknown, state.RecoveryEmailProvenance); Assert.Null(state.RecoveryEmail);
                Assert.Empty(Inbox.Messages); Assert.Null(envelope.Additional);
                break;
            default:
                Assert.Equal(requested, user.Email); Assert.False(user.EmailVerified);
                Assert.Equal(requested!.ToUpperInvariant(), state.EmailLookupKey);
                Assert.Equal(RecoveryEmailProvenance.TrustedAdminAssignment, state.RecoveryEmailProvenance);
                Assert.True(RecoveryContact.IsEligible(user, state));
                if (!send) { Assert.Empty(Inbox.Messages); Assert.Null(envelope.Additional); }
                else if (change == "failing")
                {
                    Assert.Equal("Unconfirmed", envelope.Additional!["EmailVerification"].ToString()); Assert.Empty(Inbox.Messages);
                }
                else
                {
                    Assert.Equal("Requested", envelope.Additional!["EmailVerification"].ToString());
                    Assert.Equal(requested, Assert.Single(Inbox.Messages).Destination);
                }
                break;
        }
        Assert.Equal(2, state.SecurityVersion); Assert.Equal(2, state.ContactRevision);
        Assert.Equal(("AdminEmailChanged", adminID, 2L), Assert.Single(await AuditsAsync(id, "AccountCreated", "EmailContactChanged", "EmailVerificationRequested", "SecurityDeliveryAccepted", "SecurityDeliveryUnconfirmed")));
        Assert.Equal(AuthenticationFailure.StaleOperation, Assert.IsType<AuthenticationRefused>(await RefreshAsync(host, session.Session.RefreshToken)).Code);
    }

    [Fact]
    public async Task Allowing_device_sign_in_keeps_sessions_and_taking_it_away_ends_them()
    {
        fixture.Device = new(new Dictionary<string, string> { ["service-screen"] = "Service Screen" }, "https://identity.invalid/Identity/device");
        using var host = await HostAsync();
        var id = await CreateAsync(host, NewUser(requireChange: false, sendVerification: false));
        var dto = await GetAsync(host, id);
        Assert.False(dto.AllowDeviceSignIn);
        var session = Assert.IsType<SessionIssued>(await LoginAsync(host, dto.Username, Password));
        // Allowing it restricts nothing, so the version and the session stay.
        dto.AllowDeviceSignIn = true;
        await PutAsync(host, dto);
        var (user, state) = await StateAsync(id);
        Assert.True(user.AllowDeviceSignIn); Assert.Equal(1, state.SecurityVersion);
        Assert.True((await GetAsync(host, id)).AllowDeviceSignIn);
        Assert.Equal(("DeviceSignInAllowed", adminID, 1L), Assert.Single(await AuditsAsync(id, "AccountCreated")));
        session = Assert.IsType<SessionIssued>(await RefreshAsync(host, session.Session.RefreshToken));
        // Now a screen can sign in with the account, and its session renews.
        var screen = await SignInScreenAsync(host, dto.Username);
        screen = Assert.IsType<SessionIssued>(await RefreshAsync(host, screen)).Session.RefreshToken;
        // Taking it away ends every session of the account at its next refresh, the screen's included.
        dto = await GetAsync(host, id);
        dto.AllowDeviceSignIn = false;
        await PutAsync(host, dto);
        (user, state) = await StateAsync(id);
        Assert.False(user.AllowDeviceSignIn); Assert.Equal(2, state.SecurityVersion);
        Assert.Equal(("DeviceSignInRemoved", adminID, 2L), (await AuditsAsync(id, "AccountCreated", "DeviceSignInAllowed")).Single());
        Assert.Equal(AuthenticationFailure.StaleOperation, Assert.IsType<AuthenticationRefused>(await RefreshAsync(host, session.Session.RefreshToken)).Code);
        Assert.Equal(AuthenticationFailure.StaleOperation, Assert.IsType<AuthenticationRefused>(await RefreshAsync(host, screen)).Code);
    }

    // A screen asks for codes, a phone types the account's username and password, and the screen collects its session.
    // Returns the screen's refresh token.
    private static async Task<string> SignInScreenAsync(LegacyIdentityHttpHost<IdentityTestDbContext> host, string username, string password = Password)
    {
        var started = Assert.IsType<DeviceAuthorizationStarted>(await IdentityHttpHost.Read(await host.Client.PostAsJsonAsync(
            "/api/identity/v2/device/authorize", new StartDeviceAuthorizationRequest("service-screen"))));
        Assert.IsType<DeviceAuthorizationView>(await IdentityHttpHost.Read(await host.Client.PostAsJsonAsync(
            "/api/identity/v2/device/approve", new ApproveDeviceRequest(started.UserCode, username, password))));
        var issued = await IdentityHttpHost.Read(await host.Client.PostAsJsonAsync(
            "/api/identity/v2/device/token", new DeviceTokenRequest(started.DeviceCode)));
        return Assert.IsType<SessionIssued>(issued).Session.RefreshToken;
    }

    [Theory]
    [InlineData("allowed")]
    [InlineData("not-allowed")]
    [InlineData("audit-fails")]
    public async Task Creating_an_account_that_allows_device_sign_in_audits_who_allowed_it_in_the_same_save(string scenario)
    {
        using var host = await HostAsync(interceptors: scenario == "audit-fails" ? [new DeviceAuditFault()] : Array.Empty<IInterceptor>());
        var dto = NewUser(requireChange: false, sendVerification: false);
        dto.AllowDeviceSignIn = scenario != "not-allowed";
        await using var db = fixture.CreateContext();
        if (scenario == "audit-fails")
        {
            HttpResponseMessage? failed = null;
            try { failed = await host.Client.PostAsJsonAsync("/api/IdentityUser", dto); }
            catch (Exception error) when (error is not Xunit.Sdk.XunitException) { }
            Assert.True(failed is null || failed.StatusCode == HttpStatusCode.InternalServerError);
            failed?.Dispose();
            // The audit row is written in the creation's own transaction, so when it fails the account is not created.
            Assert.False(await db.Users.IgnoreQueryFilters().AnyAsync(x => x.Username == dto.Username));
            return;
        }
        using var response = await host.Client.PostAsJsonAsync("/api/IdentityUser", dto);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = long.Parse((await response.Content.ReadFromJsonAsync<ShiftEntityResponse<UserDTO>>())!.Entity!.ID!);
        var (user, state) = await StateAsync(id);
        Assert.Equal(dto.AllowDeviceSignIn, user.AllowDeviceSignIn); Assert.Equal(1, state.SecurityVersion);
        var audits = await db.Set<AuthenticationAuditEvent>().AsNoTracking().Where(x => x.UserID == id).ToListAsync();
        Assert.Equal(dto.AllowDeviceSignIn ? new[] { "AccountCreated", "DeviceSignInAllowed" } : new[] { "AccountCreated" }, audits.Select(x => x.Outcome).Order());
        // Both rows name the same operator, the account's first version and the same moment.
        Assert.All(audits, x => Assert.Equal((adminID, 1L, audits[0].CreatedAt), (x.ActorUserID ?? 0, x.SecurityVersion, x.CreatedAt)));
    }

    [Fact]
    public async Task Allowing_device_sign_in_clears_an_owed_password_change_in_the_same_save()
    {
        fixture.Device = new(new Dictionary<string, string> { ["service-screen"] = "Service Screen" }, "https://identity.invalid/Identity/device");
        using var host = await HostAsync();
        var id = await CreateAsync(host, NewUser(requireChange: true, sendVerification: false));
        var username = (await GetAsync(host, id)).Username;
        Assert.Equal(AuthenticationStep.PasswordChange, Assert.IsType<ChallengeRequired>(await LoginAsync(host, username, Password)).Challenge.Step);

        // The flag is part of the stale-row check: a save whose row changed after it was read is refused, and the
        // device sign-in it asked for is not kept.
        using (var gate = new AdmissionGate("LegacyAdmission"))
        using (var gated = await HostAsync(observe: gate.Observe))
        {
            var stale = await GetAsync(gated, id);
            stale.AllowDeviceSignIn = true;
            var pending = gated.Client.PutAsJsonAsync($"/api/IdentityUser/{id}", stale);
            try
            {
                await gate.Entered.WaitAsync(TimeSpan.FromSeconds(10));
                await using var db = fixture.CreateContext();
                await db.Users.Where(x => x.ID == id).ExecuteUpdateAsync(x => x.SetProperty(u => u.RequireChangePassword, false));
            }
            finally { gate.Release(); }
            using var refused = await pending;
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.False((await StateAsync(id)).User.AllowDeviceSignIn);
            await using var restore = fixture.CreateContext();
            await restore.Users.Where(x => x.ID == id).ExecuteUpdateAsync(x => x.SetProperty(u => u.RequireChangePassword, true));
        }

        // The form loads the account with the choice ticked (the DTO's default) and sends no password, so the save
        // asks for nothing but device sign-in.
        var dto = await GetAsync(host, id);
        dto.AllowDeviceSignIn = true;
        await PutAsync(host, dto);
        var (user, state) = await StateAsync(id);
        Assert.True(user.AllowDeviceSignIn); Assert.False(user.RequireChangePassword); Assert.Equal(1, state.SecurityVersion);
        Assert.Equal(("DeviceSignInAllowed", adminID, 1L), Assert.Single(await AuditsAsync(id, "AccountCreated")));
        // The account now signs in and renews with no step, and a phone signs a screen in as it with no step.
        var session = Assert.IsType<SessionIssued>(await LoginAsync(host, username, Password));
        Assert.IsType<SessionIssued>(await RefreshAsync(host, session.Session.RefreshToken));
        var screen = await SignInScreenAsync(host, username);
        Assert.IsType<SessionIssued>(await RefreshAsync(host, screen));
    }

    [Theory]
    [InlineData("create")]
    [InlineData("allowed")]
    [InlineData("allowing")]
    [InlineData("bulk")]
    public async Task Asking_for_a_password_change_on_an_account_that_allows_device_sign_in_is_refused_and_changes_nothing(string save)
    {
        using var host = await HostAsync();
        var device = NewUser(requireChange: true, sendVerification: false);
        device.AllowDeviceSignIn = save != "allowing";
        if (save == "create")
        {
            using var created = await host.Client.PostAsJsonAsync("/api/IdentityUser", device);
            Assert.Equal(nameof(UserDTO.RequireChangeAtNextLogin), (await DeviceChangeRefusedAsync(created)).For);
            await using var db = fixture.CreateContext();
            Assert.False(await db.Users.IgnoreQueryFilters().AnyAsync(x => x.Username == device.Username));
            return;
        }
        device.RequireChangeAtNextLogin = false;
        var id = await CreateAsync(host, device);
        var plain = await CreateAsync(host, NewUser(requireChange: false, sendVerification: false));
        var audits = (await AuditsAsync(id)).Order().ToList();
        HttpResponseMessage response;
        if (save == "bulk")
            response = await host.Client.PostAsJsonAsync("/api/IdentityUser/AssignRandomPasswords?requireChangeAtNextLogin=true",
                new SelectStateDTO<UserListDTO> { Items = [new() { ID = id.ToString() }, new() { ID = plain.ToString() }] });
        else
        {
            var dto = await GetAsync(host, id);
            dto.AllowDeviceSignIn = true; dto.Password = OtherPassword; dto.RequireChangeAtNextLogin = true;
            response = await host.Client.PutAsJsonAsync($"/api/IdentityUser/{id}", dto);
        }
        var message = await DeviceChangeRefusedAsync(response);
        response.Dispose();
        // The bulk answer names the accounts that allow device sign-in; a form answer points at the checkbox.
        if (save == "bulk") Assert.Equal(device.Username, Assert.Single(message.SubMessages!).Title);
        else Assert.Equal(nameof(UserDTO.RequireChangeAtNextLogin), message.For);
        foreach (var (target, allowed) in new[] { (id, save != "allowing"), (plain, false) })
        {
            var (user, state) = await StateAsync(target);
            Assert.Equal(allowed, user.AllowDeviceSignIn); Assert.False(user.RequireChangePassword);
            Assert.True(HashService.VerifyVersionedPassword(Password, user.Salt, user.PasswordHash)); Assert.Equal(1, state.SecurityVersion);
        }
        Assert.Equal(audits, (await AuditsAsync(id)).Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Turning_device_sign_in_off_leaves_the_password_change_off_until_an_administrator_asks_for_it(bool ask)
    {
        using var host = await HostAsync();
        var created = NewUser(requireChange: false, sendVerification: false);
        created.AllowDeviceSignIn = true;
        var id = await CreateAsync(host, created);
        var dto = await GetAsync(host, id);
        dto.AllowDeviceSignIn = false;
        // An administrator who wants the change asks for it explicitly, here in the same save.
        if (ask) { dto.Password = OtherPassword; dto.RequireChangeAtNextLogin = true; }
        await PutAsync(host, dto);
        var (user, state) = await StateAsync(id);
        Assert.False(user.AllowDeviceSignIn); Assert.Equal(ask, user.RequireChangePassword); Assert.Equal(2, state.SecurityVersion);
        Assert.Equal(ask ? new[] { "AdminPasswordSetRequiringChange", "DeviceSignInRemoved" } : new[] { "DeviceSignInRemoved" },
            (await AuditsAsync(id, "AccountCreated", "DeviceSignInAllowed")).Select(x => x.Outcome).Order());
        var login = await LoginAsync(host, dto.Username, ask ? OtherPassword : Password);
        if (ask) Assert.Equal(AuthenticationStep.PasswordChange, Assert.IsType<ChallengeRequired>(login).Challenge.Step);
        else Assert.IsType<SessionIssued>(login);
    }

    [Fact]
    public async Task The_configured_default_never_asks_an_account_that_allows_device_sign_in_for_a_password_change()
    {
        fixture.Device = new(new Dictionary<string, string> { ["service-screen"] = "Service Screen" }, "https://identity.invalid/Identity/device");
        using var host = await HostAsync();
        var device = NewUser(requireChange: false, sendVerification: false);
        device.AllowDeviceSignIn = true;
        var deviceID = await CreateAsync(host, device);
        var plainID = await CreateAsync(host, NewUser(requireChange: false, sendVerification: false));
        // No choice in the request: the host's Security.RequirePasswordChange (true here) applies to the plain account only.
        using var response = await host.Client.PostAsJsonAsync("/api/IdentityUser/AssignRandomPasswords",
            new SelectStateDTO<UserListDTO> { Items = [new() { ID = deviceID.ToString() }, new() { ID = plainID.ToString() }] });
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var envelope = (await response.Content.ReadFromJsonAsync<ShiftEntityResponse<IEnumerable<UserInfoDTO>>>())!;
        var assigned = System.Text.Json.JsonSerializer.Deserialize<List<UserInfoDTO>>(((System.Text.Json.JsonElement)envelope.Additional!["Users"]).GetRawText(),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        foreach (var (id, deviceAccount) in new[] { (deviceID, true), (plainID, false) })
        {
            var (user, state) = await StateAsync(id);
            Assert.Equal(!deviceAccount, user.RequireChangePassword); Assert.Equal(2, state.SecurityVersion);
            Assert.Equal((PasswordAudit(!deviceAccount), adminID, 2L), Assert.Single(await AuditsAsync(id, "AccountCreated", "DeviceSignInAllowed")));
        }
        // The device account's new password signs a screen in with no step.
        var password = assigned.Single(x => x.ID == deviceID.ToString()).PlainTextPassword!;
        Assert.IsType<SessionIssued>(await RefreshAsync(host, await SignInScreenAsync(host, device.Username, password)));
    }

    // The refusal every writer gives for a password change on an account that allows device sign-in.
    private static async Task<Message> DeviceChangeRefusedAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        var message = (await response.Content.ReadFromJsonAsync<ShiftEntityResponse<UserDTO>>())!.Message!;
        Assert.Equal("Validation Error", message.Title);
        Assert.Equal("Accounts that allow device sign-in can't be asked to change their password at next sign-in.", message.Body);
        return message;
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("unchanged")]
    public async Task Update_phone_increments_the_version_and_clears_its_verification_only_when_it_changes(string change)
    {
        using var host = await HostAsync();
        var phone = Phone; var otherPhone = Phone;
        var id = await CreateAsync(host, NewUser(requireChange: false, sendVerification: false, phone: phone));
        await using (var setup = fixture.CreateContext())
            await setup.Users.Where(x => x.ID == id).ExecuteUpdateAsync(x => x.SetProperty(u => u.PhoneVerified, true));
        var session = Assert.IsType<SessionIssued>(await LoginAsync(host, (await GetAsync(host, id)).Username, Password));
        var dto = await GetAsync(host, id);
        dto.Phone = change == "changed" ? otherPhone : dto.Phone;
        await PutAsync(host, dto);
        var (user, state) = await StateAsync(id);
        if (change == "changed")
        {
            Assert.Equal(PhoneNumber.GetFormattedPhone(otherPhone), user.Phone); Assert.False(user.PhoneVerified);
            Assert.Equal(2, state.SecurityVersion); Assert.Equal(1, state.ContactRevision);
            Assert.Equal(("AdminPhoneChanged", adminID, 2L), Assert.Single(await AuditsAsync(id, "AccountCreated")));
            Assert.Equal(AuthenticationFailure.StaleOperation, Assert.IsType<AuthenticationRefused>(await RefreshAsync(host, session.Session.RefreshToken)).Code);
        }
        else
        {
            Assert.Equal(PhoneNumber.GetFormattedPhone(phone), user.Phone); Assert.True(user.PhoneVerified);
            Assert.Equal(1, state.SecurityVersion); Assert.Empty(await AuditsAsync(id, "AccountCreated"));
            Assert.IsType<SessionIssued>(await RefreshAsync(host, session.Session.RefreshToken));
        }
    }

    [Fact]
    public async Task Update_active_status_increments_the_version_and_ends_sessions_in_both_directions()
    {
        using var host = await HostAsync();
        var id = await CreateAsync(host, NewUser(requireChange: false, sendVerification: false));
        var username = (await GetAsync(host, id)).Username;
        var session = Assert.IsType<SessionIssued>(await LoginAsync(host, username, Password));
        var dto = await GetAsync(host, id); dto.IsActive = false;
        await PutAsync(host, dto);
        var (_, off) = await StateAsync(id);
        Assert.Equal(2, off.SecurityVersion);
        Assert.Equal(AuthenticationFailure.AccountUnavailable, Assert.IsType<AuthenticationRefused>(await RefreshAsync(host, session.Session.RefreshToken)).Code);
        Assert.Equal(AuthenticationFailure.AccountUnavailable, Assert.IsType<AuthenticationRefused>(await LoginAsync(host, username, Password)).Code);
        // An inactive account still accepts a correction in the same save that reactivates it.
        dto = await GetAsync(host, id); dto.IsActive = true; dto.Password = OtherPassword; dto.RequireChangeAtNextLogin = false;
        await PutAsync(host, dto);
        var (user, on) = await StateAsync(id);
        Assert.True(user.IsActive); Assert.Equal(3, on.SecurityVersion);
        Assert.Equal(new[] { "AccountActivated", "AccountDeactivated", "AdminPasswordSet" }, (await AuditsAsync(id, "AccountCreated")).Select(x => x.Outcome).Order());
        Assert.Equal(AuthenticationFailure.StaleOperation, Assert.IsType<AuthenticationRefused>(await RefreshAsync(host, session.Session.RefreshToken)).Code);
        Assert.IsType<SessionIssued>(await LoginAsync(host, username, OtherPassword));
    }

    [Fact]
    public async Task Update_permissions_increments_the_version_when_stored_grants_or_assigned_trees_change()
    {
        using var host = await HostAsync();
        long treeID;
        await using (var setup = fixture.CreateContext())
        {
            var tree = new AccessTree { Name = "Synthetic assigned " + Guid.NewGuid().ToString("N")[..8], Tree = ReadOnlyTree };
            setup.AccessTrees.Add(tree); await setup.SaveChangesAsync(); treeID = tree.ID;
        }
        var id = await CreateAsync(host, NewUser(requireChange: false, sendVerification: false));
        var username = (await GetAsync(host, id)).Username;
        var session = Assert.IsType<SessionIssued>(await LoginAsync(host, username, Password));

        // Same permissions, other spelling: the ordinary edit saves without admission.
        var dto = await GetAsync(host, id); dto.FullName = "Synthetic Form User (edited)"; dto.AccessTree = "{ }";
        await PutAsync(host, dto);
        var (user, state) = await StateAsync(id);
        Assert.Equal("Synthetic Form User (edited)", user.FullName); Assert.Equal(1, state.SecurityVersion);
        Assert.Empty(await AuditsAsync(id, "AccountCreated"));
        Assert.IsType<SessionIssued>(await RefreshAsync(host, session.Session.RefreshToken));

        // A user-specific grant changes the stored permissions.
        dto = await GetAsync(host, id); dto.AccessTree = ReadOnlyTree;
        await PutAsync(host, dto);
        (user, state) = await StateAsync(id);
        Assert.Equal(2, state.SecurityVersion); Assert.Contains("Users", user.AccessTree);
        Assert.Equal(AuthenticationFailure.StaleOperation, Assert.IsType<AuthenticationRefused>(await RefreshAsync(host, session.Session.RefreshToken)).Code);

        // An assigned tree and its removal each increment the version, even if grants overlap.
        session = Assert.IsType<SessionIssued>(await LoginAsync(host, username, Password));
        dto = await GetAsync(host, id); dto.AccessTrees = [new ShiftEntitySelectDTO { Value = treeID.ToString() }];
        await PutAsync(host, dto);
        Assert.Equal(3, (await StateAsync(id)).State.SecurityVersion);
        Assert.Equal(AuthenticationFailure.StaleOperation, Assert.IsType<AuthenticationRefused>(await RefreshAsync(host, session.Session.RefreshToken)).Code);
        dto = await GetAsync(host, id);
        Assert.Equal(treeID.ToString(), Assert.Single(dto.AccessTrees).Value);
        dto.AccessTrees = [];
        await PutAsync(host, dto);
        (user, state) = await StateAsync(id);
        Assert.Equal(4, state.SecurityVersion);
        Assert.Equal(3, (await AuditsAsync(id, "AccountCreated")).Count(x => x.Outcome == "AdminPermissionsChanged"));
        await using var verify = fixture.CreateContext();
        Assert.Empty(await verify.UserAccessTrees.Where(x => x.UserID == id).ToListAsync());
    }

    // The operator holds AccessTrees read only, so they can assign ReadOnlyTree but not BeyondTree.
    private const string BeyondTree = "{\"ShiftIdentityActions\":{\"AccessTrees\":[\"r\",\"w\"]}}";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Adding_a_tree_needs_the_operator_to_be_able_to_assign_it(bool beyond)
    {
        using var host = await HostAsync();
        var (treeID, treeName) = await CreateTreeAsync(beyond ? BeyondTree : ReadOnlyTree);
        var id = await CreateAsync(host, NewUser(requireChange: false, sendVerification: false));
        var dto = await GetAsync(host, id); dto.FullName = "Synthetic Form User (edited)";
        dto.AccessTrees = [new ShiftEntitySelectDTO { Value = treeID.ToString() }];
        using var response = await host.Client.PutAsJsonAsync($"/api/IdentityUser/{id}", dto);
        if (beyond)
        {
            AssertAssignmentRefused(await AssignmentRefusedAsync(response), "grant", treeName);
            Assert.Equal("Synthetic Form User", (await StateAsync(id)).User.FullName);
            Assert.Empty(await AssignedAsync(id));
        }
        else
        {
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            Assert.Equal([treeID], await AssignedAsync(id));
        }
    }

    // Review F7: an operator removes only a tree they could have assigned.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Removing_a_tree_needs_the_operator_to_be_able_to_assign_it(bool beyond)
    {
        using var host = await HostAsync();
        var (treeID, treeName) = await CreateTreeAsync(beyond ? BeyondTree : ReadOnlyTree);
        var id = await CreateAsync(host, NewUser(requireChange: false, sendVerification: false));
        await AssignAsync(id, treeID);
        var dto = await GetAsync(host, id); dto.FullName = "Synthetic Form User (edited)";
        Assert.Equal(treeID.ToString(), Assert.Single(dto.AccessTrees).Value);
        dto.AccessTrees = [];
        using var response = await host.Client.PutAsJsonAsync($"/api/IdentityUser/{id}", dto);
        if (beyond)
        {
            AssertAssignmentRefused(await AssignmentRefusedAsync(response), "remove", treeName);
            Assert.Equal("Synthetic Form User", (await StateAsync(id)).User.FullName);
            Assert.Equal([treeID], await AssignedAsync(id));
        }
        else
        {
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            Assert.Empty(await AssignedAsync(id));
        }
    }

    // Review F12: a tree the operator couldn't assign, left assigned, no longer blocks the user's other edits. A new
    // phone would (review F16, UserCoverSqlTests): the operator doesn't cover this user.
    [Fact]
    public async Task A_tree_beyond_the_operator_left_assigned_does_not_block_the_save()
    {
        using var host = await HostAsync();
        var (beyondID, _) = await CreateTreeAsync(BeyondTree);
        var (allowedID, _) = await CreateTreeAsync(ReadOnlyTree);
        var id = await CreateAsync(host, NewUser(requireChange: false, sendVerification: false));
        await AssignAsync(id, beyondID);
        var dto = await GetAsync(host, id); dto.FullName = "Synthetic Form User (edited)";
        dto.AccessTrees = [.. dto.AccessTrees, new ShiftEntitySelectDTO { Value = allowedID.ToString() }];
        await PutAsync(host, dto);
        Assert.Equal("Synthetic Form User (edited)", (await StateAsync(id)).User.FullName);
        Assert.Equal(new[] { beyondID, allowedID }.Order(), (await AssignedAsync(id)).Order());
    }

    // A new user has no trees, so every submitted tree is added and checked.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_new_users_trees_are_all_checked(bool beyond)
    {
        using var host = await HostAsync();
        var (allowedID, _) = await CreateTreeAsync(ReadOnlyTree);
        var (beyondID, beyondName) = await CreateTreeAsync(BeyondTree);
        var dto = NewUser(requireChange: false, sendVerification: false);
        dto.AccessTrees = beyond
            ? [new ShiftEntitySelectDTO { Value = allowedID.ToString() }, new ShiftEntitySelectDTO { Value = beyondID.ToString() }]
            : [new ShiftEntitySelectDTO { Value = allowedID.ToString() }];
        if (beyond)
        {
            using var response = await host.Client.PostAsJsonAsync("/api/IdentityUser", dto);
            AssertAssignmentRefused(await AssignmentRefusedAsync(response), "grant", beyondName);
            await using var db = fixture.CreateContext();
            Assert.False(await db.Users.IgnoreQueryFilters().AnyAsync(x => x.Username == dto.Username));
        }
        else Assert.Equal([allowedID], await AssignedAsync(await CreateAsync(host, dto)));
    }

    private async Task<(long ID, string Name)> CreateTreeAsync(string tree)
    {
        await using var db = fixture.CreateContext();
        var entity = new AccessTree { Name = "Synthetic assignment " + Guid.NewGuid().ToString("N")[..8], Tree = tree };
        db.AccessTrees.Add(entity); await db.SaveChangesAsync();
        return (entity.ID, entity.Name);
    }

    private async Task AssignAsync(long userID, long treeID)
    {
        await using var db = fixture.CreateContext();
        db.UserAccessTrees.Add(new UserAccessTree { UserID = userID, AccessTreeID = treeID }); await db.SaveChangesAsync();
    }

    private async Task<List<long>> AssignedAsync(long userID)
    {
        await using var db = fixture.CreateContext();
        return await db.UserAccessTrees.Where(x => x.UserID == userID && !x.IsDeleted).Select(x => x.AccessTreeID).ToListAsync();
    }

    private static async Task<Message> AssignmentRefusedAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ShiftEntityResponse<UserDTO>>())!.Message!;
    }

    // The refusal names each tree and, under it, the actions the operator lacks: here Write on Access Trees.
    private static void AssertAssignmentRefused(Message message, string verb, string treeName)
    {
        Assert.Equal("Error", message.Title);
        Assert.Equal($"Below Access Trees contain accesses that you can not {verb}", message.Body);
        var tree = Assert.Single(message.SubMessages!);
        Assert.Equal(treeName, tree.Title);
        Assert.Equal("Access Trees", Assert.Single(tree.SubMessages!).Title);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{\"ShiftIdentityActions\":{\"Users\":[\"r\",\"r\"]}}")]
    [InlineData("{\"ShiftIdentityActions\":{\"Users\":[2,1,1],\"DataLevelAccess\":{\"Branches\":{\"42\":[1,1]}}}}")]
    public async Task Equivalent_stored_grants_keep_the_security_version_and_session(string? storedTree)
    {
        using var host = await HostAsync();
        var id = await CreateAsync(host, NewUser(requireChange: false, sendVerification: false));
        await using (var setup = fixture.CreateContext())
            await setup.Users.Where(x => x.ID == id).ExecuteUpdateAsync(x => x.SetProperty(u => u.AccessTree, storedTree));

        var dto = await GetAsync(host, id);
        var session = Assert.IsType<SessionIssued>(await LoginAsync(host, dto.Username, Password));
        dto.FullName = "Synthetic Form User (edited)";
        await PutAsync(host, dto);

        var (user, state) = await StateAsync(id);
        Assert.Equal("Synthetic Form User (edited)", user.FullName);
        Assert.Equal(1, state.SecurityVersion);
        Assert.Empty(await AuditsAsync(id, "AccountCreated"));
        Assert.IsType<SessionIssued>(await RefreshAsync(host, session.Session.RefreshToken));
    }

    [Fact]
    public async Task Ordinary_edits_are_saved_without_admission_or_a_version_change()
    {
        var points = new List<string>();
        using var host = await HostAsync(observe: points.Add);
        var id = await CreateAsync(host, NewUser(requireChange: false, sendVerification: false));
        var session = Assert.IsType<SessionIssued>(await LoginAsync(host, (await GetAsync(host, id)).Username, Password));
        points.Clear();
        var dto = await GetAsync(host, id);
        dto.FullName = "Synthetic Form User (edited)"; dto.BirthDate = new DateTime(1990, 1, 2);
        await PutAsync(host, dto);
        var (user, state) = await StateAsync(id);
        Assert.Equal("Synthetic Form User (edited)", user.FullName); Assert.Equal(new DateTime(1990, 1, 2), user.BirthDate);
        Assert.Equal(1, state.SecurityVersion);
        Assert.Empty(await AuditsAsync(id, "AccountCreated"));
        Assert.DoesNotContain("LegacyAdmission", points);
        Assert.IsType<SessionIssued>(await RefreshAsync(host, session.Session.RefreshToken));
    }

    [Fact]
    public async Task Delete_increments_the_version_audits_the_operator_and_refuses_the_account()
    {
        using var host = await HostAsync();
        var id = await CreateAsync(host, NewUser(requireChange: false, sendVerification: false));
        var username = (await GetAsync(host, id)).Username;
        var session = Assert.IsType<SessionIssued>(await LoginAsync(host, username, Password));
        using var response = await host.Client.DeleteAsync($"/api/IdentityUser/{id}");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var (user, state) = await StateAsync(id);
        Assert.True(user.IsDeleted); Assert.Equal(2, state.SecurityVersion);
        Assert.Equal(("AccountDeleted", adminID, 2L), Assert.Single(await AuditsAsync(id, "AccountCreated")));
        Assert.Equal(AuthenticationFailure.AccountUnavailable, Assert.IsType<AuthenticationRefused>(await RefreshAsync(host, session.Session.RefreshToken)).Code);
        // A deleted account is not found by its username, as in the deployed login.
        Assert.Equal(AuthenticationFailure.InvalidProof, Assert.IsType<AuthenticationRefused>(await LoginAsync(host, username, Password)).Code);
    }

    [Fact]
    public async Task A_deleted_users_username_and_email_can_be_given_to_a_new_account()
    {
        using var host = await HostAsync();
        var email = $"reused-{Guid.NewGuid():N}@example.invalid";
        var first = NewUser(email: email, requireChange: false, sendVerification: false);
        var id = await CreateAsync(host, first);
        using (var response = await host.Client.DeleteAsync($"/api/IdentityUser/{id}"))
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var (_, released) = await StateAsync(id);
        Assert.Null(released.UsernameLookupKey); Assert.Null(released.EmailLookupKey);

        // The same username and email, spelled in another case: the lookup keys would have been equal.
        var second = NewUser(email: email.ToUpperInvariant(), requireChange: false, sendVerification: false);
        second.Username = first.Username.ToUpperInvariant();
        var newID = await CreateAsync(host, second);

        var (_, state) = await StateAsync(newID);
        Assert.Equal(first.Username.ToUpperInvariant(), state.UsernameLookupKey);
        Assert.Equal(email.ToUpperInvariant(), state.EmailLookupKey);
        Assert.IsType<SessionIssued>(await LoginAsync(host, second.Username, Password));
    }

    [Theory]
    [InlineData("self", HttpStatusCode.Forbidden)]
    [InlineData("permission", HttpStatusCode.Forbidden)]
    [InlineData("stale-proof", HttpStatusCode.Forbidden)]
    [InlineData("protected", HttpStatusCode.Forbidden)]
    public async Task Sensitive_changes_are_refused_for_an_ineligible_operator_or_target_and_save_nothing(string scenario, HttpStatusCode expected)
    {
        using var host = await HostAsync(legacyToken: scenario != "stale-proof");
        var id = scenario == "self" ? adminID : await CreateAsync(host, NewUser(requireChange: false, sendVerification: false));
        var before = await StateAsync(id);
        try
        {
            if (scenario == "permission")
                await using (var setup = fixture.CreateContext())
                    await setup.Users.Where(x => x.ID == adminID).ExecuteUpdateAsync(x => x.SetProperty(u => u.AccessTree, ReadOnlyTree));
            if (scenario == "protected")
                await using (var setup = fixture.CreateContext())
                    await setup.Users.Where(x => x.ID == id).ExecuteUpdateAsync(x => x.SetProperty(u => u.IsProtected, true));
            if (scenario == "stale-proof") await AgeOperatorAsync(host);
            var dto = await GetAsync(host, id);
            dto.Password = OtherPassword; dto.FullName = "Synthetic Form User (edited)";
            using var response = await host.Client.PutAsJsonAsync($"/api/IdentityUser/{id}", dto);
            Assert.Equal(expected, response.StatusCode);
            var (user, state) = await StateAsync(id);
            Assert.Equal(before.User.FullName, user.FullName);
            Assert.Equal(before.User.PasswordHash, user.PasswordHash);
            Assert.Equal(1, state.SecurityVersion);
            Assert.Empty(await AuditsAsync(id, "AccountCreated"));
            if (scenario == "self")
            {
                // Ordinary edits of the operator's own row need no admission and still save.
                var own = await GetAsync(host, id); own.FullName = "Synthetic Operator (edited)";
                await PutAsync(host, own);
                Assert.Equal("Synthetic Operator (edited)", (await StateAsync(id)).User.FullName);
            }
        }
        finally
        {
            await using var restore = fixture.CreateContext();
            await restore.Users.Where(x => x.ID == adminID).ExecuteUpdateAsync(x => x.SetProperty(u => u.AccessTree, AdminTree).SetProperty(u => u.FullName, "Synthetic User"));
            await restore.Users.Where(x => x.ID == id).ExecuteUpdateAsync(x => x.SetProperty(u => u.IsProtected, false));
        }
    }

    [Fact]
    public async Task A_fresh_staged_session_is_accepted_as_a_full_proof_operator()
    {
        var points = new List<string>();
        using var host = await HostAsync(legacyToken: false, observe: points.Add);
        var id = await CreateAsync(host, NewUser(requireChange: false, sendVerification: false));
        var dto = await GetAsync(host, id); dto.Password = OtherPassword;
        await PutAsync(host, dto);
        var (user, state) = await StateAsync(id);
        Assert.True(HashService.VerifyVersionedPassword(OtherPassword, user.Salt, user.PasswordHash));
        Assert.Equal(2, state.SecurityVersion);
        Assert.Equal(("AdminPasswordSetRequiringChange", adminID, 2L), Assert.Single(await AuditsAsync(id, "AccountCreated")));
        Assert.Contains("LegacyAdmission", points); Assert.Contains("AdmissionLock", points); Assert.Contains("LegacyMutation", points);
    }

    [Theory]
    [InlineData("form", true)]
    [InlineData("random", true)]
    [InlineData("other-change", false)]
    public async Task Only_a_new_password_from_the_administrator_ends_a_lock(string save, bool unlocked)
    {
        using var host = await HostAsync();
        var id = await CreateAsync(host, NewUser(requireChange: false, sendVerification: false));
        var lockedUntil = new DateTime(2100, 1, 1);
        await using (var db = fixture.CreateContext())
        {
            await db.Set<UserSecurityState>().Where(x => x.UserID == id).ExecuteUpdateAsync(x => x
                .SetProperty(s => s.FailedProofs, 10).SetProperty(s => s.FailureWindowStart, clock.GetUtcNow()));
            await db.Users.Where(x => x.ID == id).ExecuteUpdateAsync(x => x
                .SetProperty(u => u.LoginAttempts, 3).SetProperty(u => u.LockDownUntil, lockedUntil));
        }

        if (save == "random")
        {
            using var response = await host.Client.PostAsJsonAsync("/api/IdentityUser/AssignRandomPasswords",
                new SelectStateDTO<UserListDTO> { Items = [new() { ID = id.ToString() }] });
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        }
        else
        {
            var dto = await GetAsync(host, id);
            // The phone is a security change too: it goes through the same admission as the password.
            if (save == "form") { dto.Password = OtherPassword; dto.RequireChangeAtNextLogin = false; }
            else dto.Phone = Phone;
            await PutAsync(host, dto);
        }

        var (user, state) = await StateAsync(id);
        Assert.Equal(2, state.SecurityVersion);
        Assert.Equal(unlocked ? 0 : 10, state.FailedProofs); Assert.Equal(unlocked, state.FailureWindowStart is null);
        Assert.Equal(unlocked ? 0 : 3, user.LoginAttempts); Assert.Equal(unlocked ? null : lockedUntil, user.LockDownUntil);
        if (save == "form") Assert.IsType<SessionIssued>(await LoginAsync(host, user.Username, OtherPassword));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Assign_random_passwords_admits_every_credential_in_one_save_and_skips_protected_rows(bool? requireChange)
    {
        using var host = await HostAsync();
        var first = await CreateAsync(host, NewUser(requireChange: false, sendVerification: false));
        var second = await CreateAsync(host, NewUser(requireChange: false, sendVerification: false));
        var guarded = await CreateAsync(host, NewUser(requireChange: false, sendVerification: false));
        await using (var setup = fixture.CreateContext())
            await setup.Users.Where(x => x.ID == guarded).ExecuteUpdateAsync(x => x.SetProperty(u => u.IsProtected, true));
        var session = Assert.IsType<SessionIssued>(await LoginAsync(host, (await GetAsync(host, first)).Username, Password));
        var query = requireChange is null ? "" : $"?requireChangeAtNextLogin={(requireChange.Value ? "true" : "false")}";
        using var response = await host.Client.PostAsJsonAsync("/api/IdentityUser/AssignRandomPasswords" + query,
            new SelectStateDTO<UserListDTO> { Items = [new() { ID = first.ToString() }, new() { ID = second.ToString() }, new() { ID = guarded.ToString() }] });
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var envelope = (await response.Content.ReadFromJsonAsync<ShiftEntityResponse<IEnumerable<UserInfoDTO>>>())!;
        var assigned = System.Text.Json.JsonSerializer.Deserialize<List<UserInfoDTO>>(((System.Text.Json.JsonElement)envelope.Additional!["Users"]).GetRawText(),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        Assert.Equal(2, assigned.Count);
        foreach (var info in assigned)
        {
            var (user, state) = await StateAsync(long.Parse(info.ID!));
            Assert.True(HashService.VerifyVersionedPassword(info.PlainTextPassword!, user.Salt, user.PasswordHash));
            // The host configures Security.RequirePasswordChange = true, so no choice means true.
            Assert.Equal(requireChange ?? true, user.RequireChangePassword);
            Assert.Equal(2, state.SecurityVersion);
            Assert.Equal((PasswordAudit(requireChange ?? true), adminID, 2L), Assert.Single(await AuditsAsync(user.ID, "AccountCreated")));
        }
        var (untouched, untouchedState) = await StateAsync(guarded);
        Assert.True(HashService.VerifyVersionedPassword(Password, untouched.Salt, untouched.PasswordHash)); Assert.Equal(1, untouchedState.SecurityVersion);
        Assert.Equal(AuthenticationFailure.StaleOperation, Assert.IsType<AuthenticationRefused>(await RefreshAsync(host, session.Session.RefreshToken)).Code);

        // A length below the shared policy minimum is refused before anything is generated.
        using var tooShort = await host.Client.PostAsJsonAsync("/api/IdentityUser/AssignRandomPasswords?passwordLength=8",
            new SelectStateDTO<UserListDTO> { Items = [new() { ID = first.ToString() }] });
        Assert.Equal(HttpStatusCode.BadRequest, tooShort.StatusCode);
        Assert.Equal(2, (await StateAsync(first)).State.SecurityVersion);
    }

    [Fact]
    public async Task Import_records_security_state_admin_provenance_and_the_creation_audit()
    {
        using var host = await HostAsync();
        var username = "synthetic-import-" + Guid.NewGuid().ToString("N")[..12];
        using var response = await host.Client.PostAsJsonAsync("/api/IdentityUser/ImportUsers", new UserImportDTO
        {
            Users = [new UserImportUserDTO { FullName = "Synthetic Import", Username = username, Email = username + "@example.invalid", CompanyBranchID = branchID }]
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        await using var db = fixture.CreateContext();
        var user = await db.Users.SingleAsync(x => x.Username == username);
        var state = await db.Set<UserSecurityState>().SingleAsync(x => x.UserID == user.ID);
        Assert.True(user.RequireChangePassword); Assert.True(user.EmailVerified); Assert.Null(user.VerificationSASToken);
        Assert.Equal(41, user.PasswordHash.Length); Assert.False(VersionedPasswordHash.NeedsUpgrade(user.PasswordHash));
        Assert.Equal(1, state.SecurityVersion); Assert.Equal(username.ToUpperInvariant(), state.UsernameLookupKey);
        Assert.Equal(RecoveryEmailProvenance.TrustedAdminAssignment, state.RecoveryEmailProvenance);
        Assert.True(RecoveryContact.IsEligible(user, state));
        Assert.Equal(("AccountCreated", adminID, 1L), Assert.Single(await AuditsAsync(user.ID)));
        Assert.Empty(host.Verifications.Sent); Assert.Empty(Inbox.Messages);
    }

    [Fact]
    public async Task Verify_phones_marks_the_saved_phone_verified_without_a_version_change()
    {
        using var host = await HostAsync();
        var id = await CreateAsync(host, NewUser(requireChange: false, sendVerification: false, phone: Phone));
        var session = Assert.IsType<SessionIssued>(await LoginAsync(host, (await GetAsync(host, id)).Username, Password));
        using var response = await host.Client.PostAsJsonAsync("/api/IdentityUser/VerifyPhones",
            new SelectStateDTO<UserListDTO> { Items = [new() { ID = id.ToString() }] });
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var envelope = (await response.Content.ReadFromJsonAsync<ShiftEntityResponse<IEnumerable<UserListDTO>>>())!;
        Assert.True(Assert.Single(envelope.Entity!).PhoneVerified);
        var (user, state) = await StateAsync(id);
        Assert.True(user.PhoneVerified); Assert.Equal(1, state.SecurityVersion);
        Assert.Equal(("AdminPhoneVerified", adminID, 1L), Assert.Single(await AuditsAsync(id, "AccountCreated")));
        Assert.IsType<SessionIssued>(await RefreshAsync(host, session.Session.RefreshToken));
    }

    [Fact]
    public async Task A_stale_form_save_cannot_overwrite_a_concurrent_self_service_password_change()
    {
        using var setup = await HostAsync();
        var id = await CreateAsync(setup, NewUser(requireChange: false, sendVerification: false));
        var username = (await GetAsync(setup, id)).Username;
        using var gate = new AdmissionGate("LegacyAdmission");
        using var gated = await HostAsync(observe: gate.Observe);
        var dto = await GetAsync(gated, id);
        dto.Password = OtherPassword; dto.FullName = "Synthetic Form User (edited)";
        var pending = gated.Client.PutAsJsonAsync($"/api/IdentityUser/{id}", dto);
        const string userChosen = "User chosen phrase 29!";
        try
        {
            await gate.Entered.WaitAsync(TimeSpan.FromSeconds(10));
            using var v2 = new IdentityHttpHost(fixture);
            var session = Assert.IsType<SessionIssued>(await IdentityHttpHost.Read(await v2.Client.PostAsJsonAsync("/api/identity/v2/login",
                new PasswordLoginRequest(username, Password, IdentityHttpHost.Pkce().Challenge))));
            var pkce = IdentityHttpHost.Pkce();
            var start = Assert.IsType<ChallengeRequired>(await v2.StartPasswordChangeAsync(session.Session.Token, pkce.Challenge));
            var ready = Assert.IsType<ChallengeRequired>(await v2.ProvePasswordAsync(start.Challenge.Handle!, Password, pkce.Verifier));
            Assert.IsType<PasswordChanged>(await v2.ChangePasswordAsync(ready.Challenge.Handle!, userChosen, pkce.Verifier));
        }
        finally { gate.Release(); }
        using var response = await pending;
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var (user, state) = await StateAsync(id);
        Assert.True(HashService.VerifyVersionedPassword(userChosen, user.Salt, user.PasswordHash));
        Assert.Equal("Synthetic Form User", user.FullName); Assert.Equal(2, state.SecurityVersion);
        Assert.Empty(await AuditsAsync(id, "AccountCreated", "PasswordChangeStarted", "PasswordChangePasswordProven", "PasswordChanged", "SessionIssued"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Form_save_and_staged_refresh_serialize_in_both_lock_orders(bool saveFirst)
    {
        using var setup = await HostAsync();
        var id = await CreateAsync(setup, NewUser(requireChange: false, sendVerification: false));
        var username = (await GetAsync(setup, id)).Username;
        var session = Assert.IsType<SessionIssued>(await LoginAsync(setup, username, Password));
        using var gate = new AdmissionGate("AdmissionLock");
        var signal = new SqlCommandSignal("UPDLOCK");
        using var legacy = await HostAsync(observe: saveFirst ? gate.Observe : (Action<string>?)null, interceptors: saveFirst ? Array.Empty<IInterceptor>() : [signal]);
        using var staged = new IdentityHttpHost(fixture, null, saveFirst ? (Action<string>?)null : gate.Observe, saveFirst ? [signal] : Array.Empty<IInterceptor>());
        var dto = await GetAsync(legacy, id); dto.Password = OtherPassword;
        Task<HttpResponseMessage>? save = null; Task<AuthOutcome>? refresh = null;
        if (saveFirst) save = legacy.Client.PutAsJsonAsync($"/api/IdentityUser/{id}", dto);
        else refresh = staged.RefreshAsync(session.Session.RefreshToken);
        try
        {
            await gate.Entered.WaitAsync(TimeSpan.FromSeconds(10));
            if (saveFirst) refresh = staged.RefreshAsync(session.Session.RefreshToken);
            else save = legacy.Client.PutAsJsonAsync($"/api/IdentityUser/{id}", dto);
            await signal.Entered.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(saveFirst ? refresh!.IsCompleted : save!.IsCompleted);
        }
        finally { gate.Release(); }
        using var response = await save!;
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var result = await refresh!;
        Assert.Equal(2, (await StateAsync(id)).State.SecurityVersion);
        if (saveFirst) Assert.Equal(AuthenticationFailure.StaleOperation, Assert.IsType<AuthenticationRefused>(result).Code);
        else
        {
            // Refresh admitted first returns only the old version with bounded access; it cannot renew again.
            var old = Assert.IsType<SessionIssued>(result);
            Assert.Equal("1", new JwtSecurityTokenHandler().ReadJwtToken(old.Session.Token).Claims.Single(x => x.Type == "shift_sv").Value);
            Assert.True(old.Session.TokenLifeTimeInSeconds <= 900);
            Assert.Equal(AuthenticationFailure.StaleOperation, Assert.IsType<AuthenticationRefused>(await staged.RefreshAsync(old.Session.RefreshToken)).Code);
        }
    }

    [Theory]
    [InlineData("username")]
    [InlineData("device")]
    public async Task Two_form_saves_on_one_user_serialize_and_the_second_reports_a_conflict(string firstChange)
    {
        using var setup = await HostAsync();
        var id = await CreateAsync(setup, NewUser(requireChange: false, sendVerification: false));
        using var gate = new AdmissionGate("AdmissionLock");
        using var first = await HostAsync(observe: gate.Observe);
        var signal = new SqlCommandSignal("UPDLOCK");
        using var second = await HostAsync(interceptors: [signal]);
        var a = await GetAsync(first, id); var b = await GetAsync(second, id);
        var nameA = "Renamed-" + Guid.NewGuid().ToString("N")[..8]; var nameB = "Renamed-" + Guid.NewGuid().ToString("N")[..8];
        // The second form loaded the row before the first save committed, so any change the first made refuses it.
        if (firstChange == "username") a.Username = nameA; else a.AllowDeviceSignIn = true;
        b.Username = nameB;
        var saveA = first.Client.PutAsJsonAsync($"/api/IdentityUser/{id}", a);
        Task<HttpResponseMessage>? saveB = null;
        try
        {
            await gate.Entered.WaitAsync(TimeSpan.FromSeconds(10));
            saveB = second.Client.PutAsJsonAsync($"/api/IdentityUser/{id}", b);
            await signal.Entered.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(saveB.IsCompleted);
        }
        finally { gate.Release(); }
        using var responseA = await saveA; using var responseB = await saveB!;
        Assert.Equal(HttpStatusCode.OK, responseA.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, responseB.StatusCode);
        var (user, state) = await StateAsync(id);
        Assert.Equal(firstChange == "username" ? nameA : a.Username, user.Username);
        Assert.Equal(firstChange == "device", user.AllowDeviceSignIn);
        // Allowing device sign-in restricts nothing, so only the renamed account's version moves.
        Assert.Equal(firstChange == "username" ? 2 : 1, state.SecurityVersion);
        Assert.Single(await AuditsAsync(id, "AccountCreated"));
    }

    [Fact]
    public async Task A_save_failure_after_admission_leaves_nothing_committed()
    {
        using var setup = await HostAsync();
        var id = await CreateAsync(setup, NewUser(requireChange: false, sendVerification: false));
        using var faulty = await HostAsync(interceptors: [new AdmittedSaveFault()]);
        var dto = await GetAsync(faulty, id); dto.Password = OtherPassword; dto.FullName = "Synthetic Form User (edited)";
        HttpResponseMessage? response = null;
        try { response = await faulty.Client.PutAsJsonAsync($"/api/IdentityUser/{id}", dto); }
        catch (Exception error) when (error is not Xunit.Sdk.XunitException) { }
        Assert.True(response is null || response.StatusCode == HttpStatusCode.InternalServerError);
        response?.Dispose();
        var (user, state) = await StateAsync(id);
        Assert.True(HashService.VerifyVersionedPassword(Password, user.Salt, user.PasswordHash));
        Assert.Equal("Synthetic Form User", user.FullName); Assert.Equal(1, state.SecurityVersion);
        Assert.Empty(await AuditsAsync(id, "AccountCreated"));
        // The row is fully usable afterwards.
        dto = await GetAsync(setup, id); dto.Password = OtherPassword;
        await PutAsync(setup, dto);
        Assert.Equal(2, (await StateAsync(id)).State.SecurityVersion);
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Bulk_verification_keeps_partial_results_and_never_writes_a_SAS_token()
    {
        using var host = await HostAsync(legacyToken: false);
        var first = await CreateAsync(host, NewUser(email: "accepted@example.invalid", requireChange: false, sendVerification: false));
        var second = await CreateAsync(host, NewUser(email: "missed@example.invalid", requireChange: false, sendVerification: false));
        var inbox = Inbox;
        fixture.EmailSink = new SelectiveSink(inbox, "missed@example.invalid");
        using var sender = await HostAsync(legacyToken: false);
        var selected = new SelectStateDTO<UserListDTO> { Items = [new() { ID = first.ToString() }, new() { ID = second.ToString() }] };
        using var response = await sender.Client.PostAsJsonAsync("api/IdentityUser/VerifyEmails", selected);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<ShiftEntityResponse<IEnumerable<UserInfoDTO>>>())!;
        Assert.Equal(2, result.Entity!.Count()); Assert.NotNull(result.Message);
        var statuses = Assert.IsType<System.Text.Json.JsonElement>(result.Additional!["EmailVerification"]);
        Assert.Equal("Requested", statuses.GetProperty(first.ToString()).GetString());
        Assert.Equal("Unconfirmed", statuses.GetProperty(second.ToString()).GetString());
        Assert.Equal("accepted@example.invalid", Assert.Single(inbox.Messages).Destination);
        foreach (var id in new[] { first, second })
        {
            var (user, state) = await StateAsync(id);
            Assert.Null(user.VerificationSASToken); Assert.False(user.EmailVerified); Assert.Equal(1, state.SecurityVersion);
            Assert.Equal(1, state.DeliveryCount);
            Assert.Contains(await AuditsAsync(id), x => x.Outcome == "EmailVerificationRequested" && x.ActorUserID == adminID);
        }
        await using var db = fixture.CreateContext();
        Assert.Equal(AuthenticationOperationState.AwaitingExplicitSubmit, (await db.Set<AuthenticationOperation>().SingleAsync(x => x.UserID == first)).State);
        Assert.Equal(AuthenticationOperationState.Cancelled, (await db.Set<AuthenticationOperation>().SingleAsync(x => x.UserID == second)).State);
        // A retry during the shared cooldown sends neither recipient again.
        using var retry = await sender.Client.PostAsJsonAsync("api/IdentityUser/VerifyEmails", selected);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode); Assert.Single(inbox.Messages);
    }

    [Theory]
    [InlineData("old-proof")]
    [InlineData("stale-version")]
    [InlineData("removed-permission")]
    public async Task Bulk_verification_rechecks_operator_proof_version_and_current_permission(string refusal)
    {
        using var host = await HostAsync(legacyToken: false);
        var id = await CreateAsync(host, NewUser(email: refusal + "@example.invalid", requireChange: false, sendVerification: false));
        if (refusal == "old-proof") await AgeOperatorAsync(host);
        await using (var db = fixture.CreateContext())
        {
            if (refusal == "stale-version") await db.Set<UserSecurityState>().Where(x => x.UserID == adminID).ExecuteUpdateAsync(x => x.SetProperty(s => s.SecurityVersion, 2));
            if (refusal == "removed-permission") await db.Users.Where(x => x.ID == adminID).ExecuteUpdateAsync(x => x.SetProperty(u => u.AccessTree, ReadOnlyTree));
        }
        using var response = await host.Client.PostAsJsonAsync("api/IdentityUser/VerifyEmails", new SelectStateDTO<UserListDTO> { Items = [new() { ID = id.ToString() }] });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<ShiftEntityResponse<IEnumerable<UserInfoDTO>>>())!;
        if (refusal == "old-proof")
        {
            Assert.Null(result.Message);
            Assert.Single(Inbox.Messages);
            Assert.Equal(1, (await StateAsync(id)).State.DeliveryCount);
            return;
        }
        Assert.NotNull(result.Message);
        Assert.Equal("NotRequested", Assert.IsType<System.Text.Json.JsonElement>(result.Additional!["EmailVerification"]).GetProperty(id.ToString()).GetString());
        Assert.Empty(Inbox.Messages); Assert.Equal(0, (await StateAsync(id)).State.DeliveryCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Admin_link_routes_accept_a_dashboard_key_and_refuse_conflicting_identifiers(bool verification)
    {
        using var host = await HostAsync(legacyToken: false);
        var email = "dashboard-key-" + verification + "@example.invalid";
        var id = await CreateAsync(host, NewUser(email: email, requireChange: false, sendVerification: false));
        var route = "api/identity/v2/" + (verification ? "email-verification" : "password-reset") + "/admin";
        using (var bad = await host.Client.PostAsJsonAsync(route, new { UserID = id, UserKey = id.ToString() }))
            Assert.IsType<AuthenticationRefused>(await bad.Content.ReadFromJsonAsync<AuthOutcome>());
        Assert.Empty(Inbox.Messages);
        using var accepted = await host.Client.PostAsJsonAsync(route, new { UserKey = id.ToString() });
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        Assert.Equal(email, Assert.Single(Inbox.Messages).Destination);
        Assert.Null((await StateAsync(id)).User.VerificationSASToken);
    }

    private sealed class SelectiveSink(LocalSecurityInbox inbox, string refuse) : ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.ISecurityEmailSink
    {
        public Task DeliverAsync(ShiftSoftware.ShiftIdentity.AspNetCore.Authentication.SecurityEmail message, CancellationToken ct) =>
            message.Destination == refuse ? Task.FromException(new IOException("Synthetic missed recipient")) : inbox.DeliverAsync(message, ct);
    }

    [Fact]
    public async Task Old_ordinary_session_can_create_and_import_without_fresh_confirmation()
    {
        using var host = await HostAsync(legacyToken: false);
        await AgeOperatorAsync(host);
        var created = await CreateAsync(host, NewUser(requireChange: false, sendVerification: false));
        Assert.Equal(1, (await StateAsync(created)).State.SecurityVersion);
        var username = "synthetic-import-" + Guid.NewGuid().ToString("N")[..12];
        using var response = await host.Client.PostAsJsonAsync("/api/IdentityUser/ImportUsers", new UserImportDTO
        {
            Users = [new UserImportUserDTO { FullName = "Synthetic Import", Username = username, Email = username + "@example.invalid", CompanyBranchID = branchID }]
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        await using var db = fixture.CreateContext();
        Assert.True(await db.Users.AnyAsync(x => x.Username == username));
        Assert.Empty(await db.Set<AuthenticationOperation>().Where(x => x.Purpose == AuthenticationOperationPurpose.AdministratorConfirmation).ToArrayAsync());
    }

    private async Task AgeOperatorAsync(LegacyIdentityHttpHost<IdentityTestDbContext> host)
    {
        var session = Assert.IsType<SessionIssued>(await LoginAsync(host, AdminName, fixture.Password));
        clock.Advance(TimeSpan.FromHours(20));
        var renewed = Assert.IsType<SessionIssued>(await RefreshAsync(host, session.Session.RefreshToken));
        host.Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", renewed.Session.Token);
    }

    private async Task<LegacyIdentityHttpHost<IdentityTestDbContext>> HostAsync(bool legacyToken = true, Action<string>? observe = null,
        params IInterceptor[] interceptors)
    {
        var host = new LegacyIdentityHttpHost<IdentityTestDbContext>(fixture, authority: true, observe, interceptors);
        string token;
        if (legacyToken)
        {
            // Mint the pre-cutover credential with production registration, then present it to the staged host.
            using var oldAuthority = new LegacyIdentityHttpHost<IdentityTestDbContext>(fixture);
            oldAuthority.Services.GetRequiredService<ShiftIdentityConfiguration>().Token.Issuer = fixture.Options.Issuer;
            token = (await oldAuthority.DirectSignInAsync(AdminName, fixture.Password))!.Token;
        }
        else token = Assert.IsType<SessionIssued>(await LoginAsync(host, AdminName, fixture.Password)).Session.Token;
        host.Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return host;
    }

    private static async Task<AuthOutcome> LoginAsync(LegacyIdentityHttpHost<IdentityTestDbContext> host, string username, string password)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/identity/v2/login")
        { Content = JsonContent.Create(new PasswordLoginRequest(username, password, IdentityHttpHost.Pkce().Challenge)) };
        return await IdentityHttpHost.Read(await host.Client.SendAsync(request));
    }

    private static async Task<AuthOutcome> RefreshAsync(LegacyIdentityHttpHost<IdentityTestDbContext> host, string refreshToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/identity/v2/refresh") { Content = JsonContent.Create(new RenewSessionRequest(refreshToken)) };
        return await IdentityHttpHost.Read(await host.Client.SendAsync(request));
    }

    private UserDTO NewUser(string? email = null, bool requireChange = true, bool sendVerification = true, string? phone = null) => new()
    {
        Username = "synthetic-form-" + Guid.NewGuid().ToString("N")[..12],
        FullName = "Synthetic Form User", IsActive = true, AccessTree = "{}",
        CompanyBranchID = new ShiftEntitySelectDTO { Value = branchID },
        Email = email, Phone = phone, Password = Password, RequireChangeAtNextLogin = requireChange, SendVerification = sendVerification
    };

    private static async Task<long> CreateAsync(LegacyIdentityHttpHost<IdentityTestDbContext> host, UserDTO dto)
    {
        using var response = await host.Client.PostAsJsonAsync("/api/IdentityUser", dto);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return long.Parse((await response.Content.ReadFromJsonAsync<ShiftEntityResponse<UserDTO>>())!.Entity!.ID!);
    }

    private static async Task<UserDTO> GetAsync(LegacyIdentityHttpHost<IdentityTestDbContext> host, long id)
    {
        using var response = await host.Client.GetAsync($"/api/IdentityUser/{id}");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ShiftEntityResponse<UserDTO>>())!.Entity!;
    }

    private static async Task PutAsync(LegacyIdentityHttpHost<IdentityTestDbContext> host, UserDTO dto)
    {
        using var response = await host.Client.PutAsJsonAsync($"/api/IdentityUser/{dto.ID}", dto);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private async Task<(User User, UserSecurityState State)> StateAsync(long id)
    {
        await using var db = fixture.CreateContext();
        return (await db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.ID == id),
            await db.Set<UserSecurityState>().AsNoTracking().SingleAsync(x => x.UserID == id));
    }

    private async Task<List<(string Outcome, long ActorUserID, long SecurityVersion)>> AuditsAsync(long id, params string[] except)
    {
        await using var db = fixture.CreateContext();
        // Only operator-attributed rows: the target's own sign-ins and the delivery bookkeeping carry no actor.
        return (await db.Set<AuthenticationAuditEvent>().AsNoTracking().Where(x => x.UserID == id && x.ActorUserID != null && !except.Contains(x.Outcome))
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.SecurityVersion).ToListAsync()).Select(x => (x.Outcome, x.ActorUserID ?? 0, x.SecurityVersion)).ToList();
    }

    private static string PasswordAudit(bool requireChange) => requireChange ? "AdminPasswordSetRequiringChange" : "AdminPasswordSet";

    private LocalSecurityInbox Inbox => Assert.IsType<LocalSecurityInbox>(fixture.EmailSink);

    /// <summary>Fails the flush that writes a DeviceSignInAllowed audit row, so the whole creation rolls back.</summary>
    private sealed class DeviceAuditFault : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context is { } context && context.ChangeTracker.Entries<AuthenticationAuditEvent>()
                    .Any(x => x.State == EntityState.Added && x.Entity.Outcome == "DeviceSignInAllowed"))
                throw new IOException("Synthetic audit write failure.");
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>Fails the flush of a save whose admission changed a security row, so the whole transaction rolls back.</summary>
    private sealed class AdmittedSaveFault : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context is { } context && context.ChangeTracker.Entries<UserSecurityState>().Any(x => x.State == EntityState.Modified))
                throw new IOException("Synthetic save transport failure.");
            return ValueTask.FromResult(result);
        }
    }
}
