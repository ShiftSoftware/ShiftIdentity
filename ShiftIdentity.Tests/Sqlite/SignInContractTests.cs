using Microsoft.EntityFrameworkCore;
using ShiftIdentity.Tests.Infrastructure;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests.Contract;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using Xunit;

namespace ShiftIdentity.Tests.Sqlite;

/// <summary>ShiftIdentity's own server answers the shared sign-in contract, which is recorded from it.</summary>
[Trait("Category", "Http")]
public sealed class SignInContractTests(SqliteIdentityFixture fixture) : SignInContract, IClassFixture<SqliteIdentityFixture>, IAsyncLifetime
{
    private readonly ControlledClock clock = new(DateTimeOffset.UtcNow);

    private ConfiguredIdentityHttpHost<IdentityTestDbContext> host = default!;

    protected override HttpClient Client => host.Client;

    protected override string Username => fixture.Username;

    // What only an account of ShiftIdentity has.
    protected override IReadOnlyCollection<string> OwnFields => ["UserData.UserSignature", "UserData.CompanyType"];

    protected override DateTimeOffset Now => clock.GetUtcNow();

    public async ValueTask InitializeAsync()
    {
        fixture.Clock = clock;

        await fixture.ResetAsync();
        await fixture.SetPasswordAsync(Password);

        await ChangeUserAsync(x =>
        {
            x.Email = "person@example.invalid";
            x.EmailVerified = true;
        });

        host = new(fixture, s =>
        {
            s.Authority.RotateRefreshTokens = true;
            s.Authority.DeviceClients = new() { [DeviceClient] = "A screen" };
            s.Authority.DeviceVerificationUri = "https://identity.invalid/Identity/device";
        });

        host.Client.BaseAddress = new(host.Client.BaseAddress!, "api/identity/v2/");
    }

    public ValueTask DisposeAsync()
    {
        host.Dispose();

        return ValueTask.CompletedTask;
    }

    [Fact]
    public Task ShiftIdentity_answers_the_sign_in_contract() => CheckAsync();

    protected override void Advance(TimeSpan time) => clock.Advance(time);

    protected override Task RequireNewPasswordAsync() => ChangeUserAsync(x => x.RequireChangePassword = true);

    protected override Task SetActiveAsync(bool active) => ChangeUserAsync(x => x.IsActive = active);

    protected override Task AllowDeviceAsync() => ChangeUserAsync(x => x.AllowDeviceSignIn = true);

    private async Task ChangeUserAsync(Action<User> change)
    {
        await using var db = fixture.CreateContext();

        change(await db.Users.SingleAsync(x => x.ID == fixture.UserID, Ct));

        await db.SaveChangesAsync(Ct);
    }
}
