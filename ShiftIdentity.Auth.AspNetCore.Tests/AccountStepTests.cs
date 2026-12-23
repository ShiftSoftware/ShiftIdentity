using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Throttling;
using System.Text.Json;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

/// <summary>
/// A host changes one step of an endpoint and keeps the rest: each step runs in its place, alone or under an overridden
/// <c>HandleAsync</c>, a refusal in the first one costs no attempt, and a host's own fields flow with no mapping code.
/// </summary>
public sealed class AccountStepTests
{
    private const string Phone = "+964 750 123 4567";
    private const string Password = "a long walk by the river";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Registration => new { Phone, Password };

    private static object Credentials => new { Identifier = Phone, Password };

    [Fact]
    public async Task Every_step_runs_in_its_place()
    {
        await using var host = await TestHost.StartAsync(
            auth => auth
                .Replace<LoggedRegister>()
                .Replace<LoggedSignIn>()
                .Replace<LoggedRefresh>()
                .Replace<LoggedSignOut>()
                .Replace<LoggedMe>()
                .Replace<LoggedUpdateMe>(),
            services: x => x.AddSingleton<StepLog>());

        var log = host.App.Services.GetRequiredService<StepLog>();

        await host.Client.PostJsonAsync("api/auth/register", Registration);

        Assert.Equal(["check", "fill, not saved", "may sign in, saved", "registered", "answer"], log.Take());

        var session = (await host.Client.PostJsonAsync("api/auth/login", Credentials)).Body.Get("Entity").Get("Session");

        // LoggedSignIn also overrides HandleAsync and calls the base.
        Assert.Equal(["before", "check", "may sign in, saved", "signed in", "after"], log.Take());

        var accessToken = session.Get("AccessToken").GetString();

        await host.Client.GetJsonAsync("api/auth/me", accessToken);

        Assert.Equal(["check", "answer"], log.Take());

        await host.Client.SendJsonAsync(HttpMethod.Put, "api/auth/me", new { City = "Erbil" }, accessToken);

        Assert.Equal(["check", "fill Erbil", "updated", "answer"], log.Take());

        var refreshed = await host.Client.PostJsonAsync("api/auth/refresh", new { RefreshToken = session.Get("RefreshToken").GetString() });

        Assert.Equal(["check", "refreshed"], log.Take());

        var refreshToken = refreshed.Body.Get("Entity").Get("RefreshToken").GetString();

        await host.Client.PostJsonAsync("api/auth/logout", new { RefreshToken = refreshToken });
        await host.Client.PostJsonAsync("api/auth/logout", new { RefreshToken = refreshToken });

        // The second one ended nothing.
        Assert.Equal(["check", "signed out", "check"], log.Take());
    }

    [Fact]
    public async Task A_refusal_in_the_first_step_is_not_counted_as_an_attempt()
    {
        await using var host = await TestHost.StartAsync(auth => auth.Replace<ClosedSignIn>().Replace<ClosedRegister>());

        var signIn = await host.Client.PostJsonAsync("api/auth/login", Credentials);
        var register = await host.Client.PostJsonAsync("api/auth/register", Registration);

        Assert.Equal((403, "SignInNotAllowed"), (signIn.Status, signIn.Body.Code()));
        Assert.Equal(403, register.Status);
        Assert.Equal(0, await host.WithAsync((TestDb db) => db.Set<AuthThrottleBucket>().CountAsync(Ct)));
    }

    [Fact]
    public async Task A_host_rule_for_signing_in_refuses_a_right_password_and_a_new_account_gets_no_session()
    {
        await using var host = await TestHost.StartAsync(auth => auth.Replace<NoSessionSignIn>().Replace<NoSessionRegister>());

        var register = await host.Client.PostJsonAsync("api/auth/register", Registration);
        var signIn = await host.Client.PostJsonAsync("api/auth/login", Credentials);

        Assert.Equal(200, register.Status);
        Assert.Equal(JsonValueKind.Null, register.Body.Get("Entity").Get("Session").ValueKind);
        Assert.Equal((400, "SignInNotAllowed"), (signIn.Status, signIn.Body.Code()));
    }

    [Fact]
    public async Task A_password_changed_between_its_check_and_the_session_does_not_sign_in()
    {
        await using var host = await TestHost.StartAsync(auth => auth.Replace<SlowSignIn>());

        await host.Client.PostJsonAsync("api/auth/register", Registration);

        var (status, body) = await host.Client.PostJsonAsync("api/auth/login", Credentials);

        Assert.Equal((409, "Conflict"), (status, body.Code()));

        // No session is left: not the one this sign-in made, and not the one from before the change.
        Assert.Equal(0, await host.WithAsync((TestDb db) => db.Set<CustomerSession>().CountAsync(x => x.RevokedAt == null, Ct)));
        Assert.Equal(2, await host.WithAsync((TestDb db) => db.Set<CustomerSession>().CountAsync(Ct)));
    }

    [Fact]
    public async Task A_host_own_fields_flow_with_no_mapping_code_and_the_package_members_do_not()
    {
        await using var host = await TestHost.StartAsync(auth => auth.Replace<CustomerRegister>().Replace<CustomerMe>());

        var (status, body) = await host.Client.PostJsonAsync("api/auth/register", new
        {
            Phone,
            Password,
            City = "Erbil",
            ID = 42,
            PasswordHash = new byte[] { 1 },
            RequireChangePassword = true,
        });

        Assert.Equal(200, status);
        Assert.Equal(("Erbil", Phone), (body.Get("Entity").Get("Account").Get("City").GetString(), body.Get("Entity").Get("Account").Get("Phone").GetString()));

        var customer = await host.WithAsync((TestDb db) => db.Customers.SingleAsync(Ct));

        Assert.Equal(("Erbil", 1L, 41, false), (customer.City, customer.ID, customer.PasswordHash.Length, customer.RequireChangePassword));

        var me = await host.Client.GetJsonAsync("api/auth/me", body.Get("Entity").Get("Session").Get("AccessToken").GetString());

        Assert.Equal("Erbil", me.Body.Get("Entity").Get("City").GetString());
    }

    public sealed class StepLog
    {
        private readonly List<string> lines = [];

        public void Add(string line) => lines.Add(line);

        public List<string> Take()
        {
            var taken = lines.ToList();

            lines.Clear();

            return taken;
        }
    }

    private static string Saved(Customer account) => account.ID > 0 ? "saved" : "not saved";

    public sealed class LoggedRegister(StepLog log) : RegisterEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(RegisterRequest request, AuthEndpointContext context)
        {
            log.Add("check");

            return Task.CompletedTask;
        }

        protected override Task FillAccountAsync(RegisterRequest request, Customer account, AuthEndpointContext context)
        {
            log.Add("fill, " + Saved(account));

            return Task.CompletedTask;
        }

        protected override Task<bool> CanSignInAsync(Customer account, AuthEndpointContext context)
        {
            log.Add("may sign in, " + Saved(account));

            return Task.FromResult(true);
        }

        protected override Task OnRegisteredAsync(RegisterRequest request, Customer account, AuthEndpointContext context)
        {
            log.Add("registered");

            return Task.CompletedTask;
        }

        protected override Task<AccountResponse> ToResponseAsync(Customer account, AuthEndpointContext context)
        {
            log.Add("answer");

            return base.ToResponseAsync(account, context);
        }
    }

    public sealed class LoggedSignIn(StepLog log) : SignInEndpoint<Customer, CustomerSession>
    {
        public override async Task<AuthEndpointResult<SignInResponse>> HandleAsync(SignInRequest request, AuthEndpointContext context)
        {
            log.Add("before");

            var result = await base.HandleAsync(request, context);

            log.Add("after");

            return result;
        }

        protected override Task CheckAsync(SignInRequest request, AuthEndpointContext context)
        {
            log.Add("check");

            return Task.CompletedTask;
        }

        protected override Task<bool> CanSignInAsync(Customer account, AuthEndpointContext context)
        {
            log.Add("may sign in, " + Saved(account));

            return Task.FromResult(true);
        }

        protected override Task OnSignedInAsync(SignInRequest request, Customer account, CustomerSession session, AuthEndpointContext context)
        {
            log.Add("signed in");

            return Task.CompletedTask;
        }
    }

    public sealed class LoggedRefresh(StepLog log) : RefreshEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(RefreshRequest request, AuthEndpointContext context)
        {
            log.Add("check");

            return Task.CompletedTask;
        }

        protected override Task OnRefreshedAsync(RefreshRequest request, CustomerSession session, AuthEndpointContext context)
        {
            log.Add("refreshed");

            return Task.CompletedTask;
        }
    }

    public sealed class LoggedSignOut(StepLog log) : SignOutEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(LogOutRequest request, AuthEndpointContext context)
        {
            log.Add("check");

            return Task.CompletedTask;
        }

        protected override Task OnSignedOutAsync(LogOutRequest request, AuthEndpointContext context)
        {
            log.Add("signed out");

            return Task.CompletedTask;
        }
    }

    public sealed class LoggedMe(StepLog log) : MeEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(AuthEndpointContext context)
        {
            log.Add("check");

            return Task.CompletedTask;
        }

        protected override Task<AccountResponse> ToResponseAsync(Customer account, AuthEndpointContext context)
        {
            log.Add("answer");

            return base.ToResponseAsync(account, context);
        }
    }

    public sealed class LoggedUpdateMe(StepLog log) : UpdateMeEndpoint<Customer, CustomerSession, CustomerUpdateRequest, AccountResponse>
    {
        protected override Task CheckAsync(CustomerUpdateRequest request, AuthEndpointContext context)
        {
            log.Add("check");

            return Task.CompletedTask;
        }

        protected override Task FillAccountAsync(CustomerUpdateRequest request, Customer account, AuthEndpointContext context)
        {
            log.Add("fill " + account.City);

            return Task.CompletedTask;
        }

        protected override Task OnUpdatedAsync(CustomerUpdateRequest request, Customer account, AuthEndpointContext context)
        {
            log.Add("updated");

            return Task.CompletedTask;
        }

        protected override Task<AccountResponse> ToResponseAsync(Customer account, AuthEndpointContext context)
        {
            log.Add("answer");

            return base.ToResponseAsync(account, context);
        }
    }

    public sealed class ClosedSignIn : SignInEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(SignInRequest request, AuthEndpointContext context)
        {
            throw AuthFailure.Exception(403, AuthResultCode.SignInNotAllowed, "Closed today.");
        }
    }

    public sealed class ClosedRegister : RegisterEndpoint<Customer, CustomerSession>
    {
        protected override Task CheckAsync(RegisterRequest request, AuthEndpointContext context)
        {
            throw AuthFailure.Exception(403, AuthResultCode.SignInNotAllowed, "Closed today.");
        }
    }

    public sealed class NoSessionSignIn : SignInEndpoint<Customer, CustomerSession>
    {
        protected override Task<bool> CanSignInAsync(Customer account, AuthEndpointContext context) => Task.FromResult(false);
    }

    /// <summary>Another request changes the password while this one is between its password check and its session.</summary>
    public sealed class SlowSignIn(IServiceScopeFactory scopes) : SignInEndpoint<Customer, CustomerSession>
    {
        protected override async Task<bool> CanSignInAsync(Customer account, AuthEndpointContext context)
        {
            await using var scope = scopes.CreateAsyncScope();

            await scope.ServiceProvider.GetRequiredService<TestDb>()
                .Set<AuthSecurityState>()
                .ExecuteUpdateAsync(x => x.SetProperty(s => s.SecurityVersion, s => s.SecurityVersion + 1), context.CancellationToken);

            return true;
        }
    }

    public sealed class NoSessionRegister : RegisterEndpoint<Customer, CustomerSession>
    {
        protected override Task<bool> CanSignInAsync(Customer account, AuthEndpointContext context) => Task.FromResult(false);
    }
}
