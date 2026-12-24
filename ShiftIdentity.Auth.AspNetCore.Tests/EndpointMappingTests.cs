using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ShiftMapper;
using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

/// <summary>
/// Where the endpoints are mapped and how a host changes them: the default prefix and routes, a changed prefix and
/// route, a group turned off, an endpoint replaced (calling the base, or over the host's own request type), the
/// per-endpoint configuration, and the startup checks.
/// </summary>
public sealed class EndpointMappingTests
{
    private static void Echo(ShiftAuthEndpointsBuilder auth)
    {
        auth.Add("Echo", "Test", "POST", "echo", typeof(EchoEndpoint<EchoRequest>));
    }

    [Fact]
    public async Task An_endpoint_answers_under_the_default_prefix_in_ShiftEntity_response()
    {
        await using var host = await TestHost.StartAsync(Echo);

        var (status, body) = await host.Client.PostJsonAsync("api/auth/echo", new { Text = "hello" });

        Assert.Equal(200, status);
        Assert.Equal("hello", body.Get("Entity").Get("Text").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, body.Get("Message").ValueKind);
    }

    [Fact]
    public async Task The_prefix_can_change()
    {
        await using var host = await TestHost.StartAsync(Echo, map: o => o.Prefix = "api/account");

        Assert.Equal(200, (await host.Client.PostJsonAsync("api/account/echo", new { Text = "hello" })).Status);
        Assert.Equal(404, (await host.Client.PostJsonAsync("api/auth/echo", new { Text = "hello" })).Status);
    }

    [Fact]
    public async Task A_route_can_change()
    {
        await using var host = await TestHost.StartAsync(Echo, map: o => o.Routes["Echo"] = "say");

        Assert.Equal(200, (await host.Client.PostJsonAsync("api/auth/say", new { Text = "hello" })).Status);
        Assert.Equal(404, (await host.Client.PostJsonAsync("api/auth/echo", new { Text = "hello" })).Status);
    }

    [Fact]
    public async Task A_group_that_is_off_is_not_mapped()
    {
        await using var host = await TestHost.StartAsync(
            auth => auth
                .Add("Echo", "Test", "POST", "echo", typeof(EchoEndpoint<EchoRequest>))
                .Add("Unrelated", "Other", "GET", "unrelated", typeof(UnrelatedEndpoint)),
            map: o => o.Groups["Test"] = false);

        Assert.Equal(404, (await host.Client.PostJsonAsync("api/auth/echo", new { Text = "hello" })).Status);
        Assert.Equal(200, (await host.Client.GetJsonAsync("api/auth/unrelated")).Status);
    }

    [Fact]
    public async Task One_endpoint_that_is_off_is_not_mapped_and_the_rest_of_its_group_is()
    {
        await using var host = await TestHost.StartAsync(map: o => o.Endpoints[AuthEndpoints.Register] = false);

        Assert.Equal(404, (await host.Client.PostJsonAsync("api/auth/register", new { })).Status);
        Assert.Equal(400, (await host.Client.PostJsonAsync("api/auth/login", new { })).Status);
    }

    [Fact]
    public async Task One_endpoint_can_be_for_some_callers_only()
    {
        // Registration for the host's staff, who sign in with a scheme of the host's own.
        await using var host = await TestHost.StartAsync(
            services: x =>
            {
                x.AddAuthentication().AddScheme<AuthenticationSchemeOptions, StaffHandler>("Staff", _ => { });
                x.AddAuthorizationBuilder().AddPolicy("Staff", p => p.AddAuthenticationSchemes("Staff").RequireAuthenticatedUser());
            },
            map: o => o.Configure(AuthEndpoints.Register, x => x.RequireAuthorization("Staff")));

        var account = new { Phone = "+9647501234567", Password = "a long walk by the river" };

        Assert.Equal(401, (await host.Client.PostJsonAsync("api/auth/register", account)).Status);
        Assert.Equal(200, (await host.Client.SendJsonAsync(HttpMethod.Post, "api/auth/register", account, "staff")).Status);
        Assert.Equal(200, (await host.Client.PostJsonAsync("api/auth/login", new { Identifier = account.Phone, account.Password })).Status);
    }

    [Fact]
    public async Task A_host_endpoint_added_beside_them_is_one_of_them()
    {
        await using var host = await TestHost.StartAsync(
            auth => auth
                .Add<UnrelatedEndpoint>("Unrelated", "Mine", "GET", "unrelated")
                .Add<WhoEndpoint>("Who", "Mine", "GET", "who", signedIn: true),
            map: o => o.Routes["Unrelated"] = "own");

        Assert.Equal("unrelated", (await host.Client.GetJsonAsync("api/auth/own")).Body.Get("Entity").GetString());

        var nobody = await host.Client.GetJsonAsync("api/auth/who");

        Assert.Equal((400, "SessionUnknown"), (nobody.Status, nobody.Body.Code()));

        var registered = await host.Client.PostJsonAsync("api/auth/register", new { Phone = "+9647501234567", Password = "a long walk by the river" });
        var token = registered.Body.Get("Entity").Get("Session").Get("AccessToken").GetString();

        Assert.Equal(1, (await host.Client.GetJsonAsync("api/auth/who", token)).Body.Get("Entity").GetInt64());
    }

    [Fact]
    public async Task The_host_can_write_every_answer_its_own_way()
    {
        await using var host = await TestHost.StartAsync(Echo, map: o => o.AnswerFormat = new PlainFormat());

        var success = await host.Client.PostJsonAsync("api/auth/echo", new { Text = "hello" });
        var invalid = await host.Client.PostJsonAsync("api/auth/echo", new { Text = "" });
        var refused = await host.Client.PostJsonAsync("api/auth/refresh", new { RefreshToken = "x" });
        var nobody = await host.Client.GetJsonAsync("api/auth/me");

        Assert.Equal((200, "hello"), (success.Status, success.Body.Get("ok").Get("Text").GetString()));
        Assert.Equal((400, "Model Validation Error"), (invalid.Status, invalid.Body.Get("no").GetString()));
        Assert.Equal((400, "Sign in again."), (refused.Status, refused.Body.Get("no").GetString()));
        Assert.Equal((400, "Sign in again."), (nobody.Status, nobody.Body.Get("no").GetString()));
    }

    [Fact]
    public async Task A_set_of_the_host_own_endpoints_needs_none_of_the_accounts()
    {
        var builder = WebApplication.CreateSlimBuilder();

        builder.WebHost.UseTestServer();

        await using var app = builder.Build();

        var set = new AuthEndpointSet()
            .Add<EchoEndpoint<EchoRequest>>("Echo", "Mine", "POST", "echo")
            .Add<UnrelatedEndpoint>("Unrelated", "Mine", "GET", "unrelated")
            .Add<RefusingEndpoint>("Refuse", "Mine", "GET", "refuse");

        app.MapGroup("api/own").MapAuthEndpointSet(set, o =>
        {
            o.Prefix = "";
            o.Endpoints["Unrelated"] = false;
        });

        await app.StartAsync(TestContext.Current.CancellationToken);

        using var client = app.GetTestClient();

        Assert.Equal(200, (await client.PostJsonAsync("api/own/echo", new { Text = "hello" })).Status);
        Assert.Equal(400, (await client.PostJsonAsync("api/own/echo", new { Text = "" })).Status);
        Assert.Equal(404, (await client.GetJsonAsync("api/own/unrelated")).Status);

        // The host's own to answer.
        await Assert.ThrowsAsync<ShiftEntityException>(() => client.GetJsonAsync("api/own/refuse"));

        Assert.Contains("'Nothing'", Assert.Throws<InvalidOperationException>(() => app.MapAuthEndpointSet(set, o => o.Endpoints["Nothing"] = false)).Message);
    }

    [Fact]
    public async Task A_replaced_endpoint_calls_the_base_and_changes_the_answer()
    {
        await using var host = await TestHost.StartAsync(auth => auth
            .Add("Echo", "Test", "POST", "echo", typeof(EchoEndpoint<EchoRequest>))
            .Replace<EchoEndpoint<EchoRequest>, LoudEcho>());

        var (_, body) = await host.Client.PostJsonAsync("api/auth/echo", new { Text = "hello" });

        Assert.Equal("HELLO", body.Get("Entity").Get("Text").GetString());
    }

    [Fact]
    public async Task A_replacement_over_the_host_own_request_type_binds_its_extra_fields()
    {
        await using var host = await TestHost.StartAsync(auth => auth
            .Add("Echo", "Test", "POST", "echo", typeof(EchoEndpoint<EchoRequest>))
            .Replace<EchoEndpoint<EchoRequest>, LongerEcho>());

        var (_, body) = await host.Client.PostJsonAsync("api/auth/echo", new { Text = "hello", Suffix = "!" });

        Assert.Equal("hello!", body.Get("Entity").Get("Text").GetString());
    }

    [Fact]
    public async Task A_replacement_must_be_the_same_endpoint()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => TestHost.StartAsync(auth => auth
            .Add("Echo", "Test", "POST", "echo", typeof(EchoEndpoint<EchoRequest>))
            .Replace<EchoEndpoint<EchoRequest>, UnrelatedEndpoint>()));

        Assert.Contains("cannot replace", error.Message);
    }

    [Fact]
    public async Task Only_a_registered_endpoint_can_be_replaced()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => TestHost.StartAsync(auth => auth
            .Replace<EchoEndpoint<EchoRequest>, LoudEcho>()));

        Assert.Contains("not one of the registered auth endpoints", error.Message);
    }

    [Fact]
    public async Task A_thrown_ShiftEntityException_answers_its_status_message_and_code()
    {
        await using var host = await TestHost.StartAsync(auth => auth.Add("Refuse", "Test", "GET", "refuse", typeof(RefusingEndpoint)));

        var (status, body) = await host.Client.GetJsonAsync("api/auth/refuse");

        Assert.Equal(403, status);
        Assert.Equal("This account cannot sign in.", body.Get("Message").Get("Title").GetString());
        Assert.Equal("SignInNotAllowed", body.Get("Additional").Get("Code").GetString());
    }

    [Fact]
    public async Task A_failed_result_answers_its_status_message_and_code()
    {
        await using var host = await TestHost.StartAsync(auth => auth.Add("SlowDown", "Test", "GET", "slow", typeof(SlowDownEndpoint)));

        var (status, body) = await host.Client.GetJsonAsync("api/auth/slow");

        Assert.Equal(429, status);
        Assert.Equal("Too many attempts.", body.Get("Message").Get("Title").GetString());
        Assert.Equal("TooManyAttempts", body.Get("Additional").Get("Code").GetString());
    }

    [Fact]
    public async Task A_request_that_fails_its_validation_answers_400_with_the_field_named()
    {
        await using var host = await TestHost.StartAsync(Echo);

        var (status, body) = await host.Client.PostJsonAsync("api/auth/echo", new { Text = "" });

        Assert.Equal(400, status);
        Assert.Equal("Text", body.Get("Message").Get("SubMessages")[0].Get("For").GetString());
    }

    [Fact]
    public async Task One_endpoint_can_be_configured_like_any_minimal_API_endpoint()
    {
        await using var host = await TestHost.StartAsync(Echo, map: o => o.Configure("Echo", e => e.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers["X-Configured"] = "yes";

            return await next(context);
        })));

        using var response = await host.Client.PostAsync(
            "api/auth/echo",
            System.Net.Http.Json.JsonContent.Create(new { Text = "hello" }),
            TestContext.Current.CancellationToken);

        Assert.Equal("yes", response.Headers.GetValues("X-Configured").Single());
    }

    [Fact]
    public async Task Each_endpoint_carries_its_name_and_group()
    {
        await using var host = await TestHost.StartAsync(Echo);

        var endpoint = host.App.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints
            .Single(x => x.Metadata.GetMetadata<ShiftAuthEndpointMetadata>() is { Group: "Test" });

        Assert.Equal(new ShiftAuthEndpointMetadata("Echo", "Test"), endpoint.Metadata.GetMetadata<ShiftAuthEndpointMetadata>());
    }

    [Fact]
    public async Task The_returned_group_takes_the_host_own_endpoints_beside_them()
    {
        // The host's own signed-in endpoint: the package's scheme is the only one, so it is the default.
        await using var host = await TestHost.StartAsync(group: x =>
        {
            x.MapGet("mine", () => "mine");
            x.MapGet("who", (System.Security.Claims.ClaimsPrincipal user) => user.AccountID()).RequireAuthorization();
        });

        Assert.Equal("mine", await host.Client.GetStringAsync("api/auth/mine", TestContext.Current.CancellationToken));
        Assert.Equal(401, (await host.Client.GetJsonAsync("api/auth/who")).Status);

        var registered = await host.Client.PostJsonAsync(
            "api/auth/register",
            new { Phone = "+964 750 123 4567", Password = "a long walk by the river" });

        var token = registered.Body.Get("Entity").Get("Session").Get("AccessToken").GetString();

        Assert.Equal(1, (await host.Client.GetJsonAsync("api/auth/who", token)).Body.GetInt64());
    }

    [Theory]
    [InlineData("route")]
    [InlineData("group")]
    [InlineData("configure")]
    public async Task A_name_that_is_not_an_endpoint_or_a_group_stops_the_mapping(string where)
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => TestHost.StartAsync(Echo, map: o =>
        {
            if (where == "route")
                o.Routes["Ecco"] = "x";
            else if (where == "group")
                o.Groups["Tset"] = false;
            else
                o.Configure("Ecco", _ => { });
        }));

        Assert.Contains("name no such", error.Message);
    }

    [Fact]
    public async Task Mapping_needs_the_registration()
    {
        var builder = WebApplication.CreateSlimBuilder();

        await using var app = builder.Build();

        var error = Assert.Throws<InvalidOperationException>(() => app.MapShiftAuthEndpoints<Customer, CustomerSession>());

        Assert.Contains("AddShiftAuthEndpoints", error.Message);
    }

    [Fact]
    public async Task The_endpoints_are_registered_once()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => TestHost.StartAsync(services: x =>
            x.AddShiftAuthEndpoints<TestDb, Customer, CustomerSession>()));

        Assert.Contains("once", error.Message);
    }

    [Fact]
    public async Task A_map_an_endpoint_needs_that_the_host_mapper_lacks_stops_the_mapping()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => TestHost.StartAsync(auth =>
            auth.Add("Mapped", "Test", "POST", "mapped", typeof(MappingEndpoint))));

        Assert.Contains("EchoRequest → Customer", error.Message);
    }

    [Fact]
    public async Task A_map_the_host_mapper_has_lets_the_mapping_go_on()
    {
        await using var host = await TestHost.StartAsync(
            auth => auth.Add("Mapped", "Test", "POST", "mapped", typeof(MappingEndpoint)),
            services: x => x.AddSingleton<IMapper>(new MapperWith(typeof(EchoRequest), typeof(Customer))));

        Assert.Equal(200, (await host.Client.PostJsonAsync("api/auth/mapped", new { Text = "hello" })).Status);
    }

    private sealed class MapperWith(Type source, Type destination) : IMapper
    {
        public bool CanMap(Type from, Type to) => from == source && to == destination;

        public TDestination Map<TDestination>(object value) => throw new NotSupportedException();

        public TDestination Map<TSource, TDestination>(TSource value) => throw new NotSupportedException();

        public TDestination Map<TSource, TDestination>(TSource value, TDestination target) => throw new NotSupportedException();

        public void Configure(ShiftMapperConfigurationSurface surface) => throw new NotSupportedException();

        public IQueryable<TDestination> ProjectTo<TSource, TDestination>(IQueryable<TSource> query) => throw new NotSupportedException();
    }
}
