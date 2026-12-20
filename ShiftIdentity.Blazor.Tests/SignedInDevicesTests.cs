using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftBlazor.Extensions;
using ShiftSoftware.ShiftIdentity.Blazor;
using ShiftSoftware.ShiftIdentity.Blazor.Extensions;
using ShiftSoftware.ShiftIdentity.Blazor.Services;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Core.Localization;
using ShiftSoftware.ShiftIdentity.Dashboard.Blazor.Extensions;
using ShiftSoftware.ShiftIdentity.Dashboard.Blazor.Pages.UserManager;
using MudBlazor;
using Xunit;

namespace ShiftIdentity.Blazor.Tests;

/// <summary>
/// Signed-in devices in the dashboard: the client calls, logging out, and the button on the profile and the user form that
/// opens them in a dialog. The Identity host maps the device routes only while it rotates refresh tokens; without them
/// there is no button, and an access token without a session ID says so before the host is asked.
/// </summary>
[Trait("Category", "Ui")]
public sealed class SignedInDevicesTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static List<SignedInDeviceView> Devices() =>
    [
        new(11, "Dashboard", null, "Edge", "Windows", Now.AddDays(-2), Now, Current: true),
        new(12, "Dashboard", SignInProvider.Microsoft, "Safari", "iOS", Now.AddDays(-5), Now.AddHours(-3), Current: false),
        new(13, "Orders", null, null, null, Now.AddDays(-9), Now.AddDays(-1), Current: false),
    ];

    [Fact]
    public async Task The_list_reads_and_a_host_without_the_routes_reads_as_unavailable()
    {
        var host = new DeviceHost(Devices());
        var flow = new AuthenticationFlow(host.Client(), new RecordingStore().Session);

        var access = AuthenticationFlowTests.Session(sessionID: 11).Session.Token;

        var read = Assert.IsType<SignedInDevicesRead>(await flow.ReadDevicesAsync(access, "user-key"));
        Assert.Equal(3, read.Devices.Count);
        Assert.Equal(("GET", "/api/identity/v2/sessions/user-key", access), (host.Requests[0].Method, host.Requests[0].Path, host.Requests[0].Credential));

        host.Mapped = false;
        Assert.Equal(new AuthenticationRefused(AuthenticationFailure.Unavailable), await flow.ReadDevicesAsync(access));
        Assert.Equal(2, host.Requests.Count);
    }

    [Fact]
    public async Task Without_a_session_in_the_access_token_the_host_is_not_asked()
    {
        var host = new DeviceHost(Devices());
        var flow = new AuthenticationFlow(host.Client(), new RecordingStore().Session);

        foreach (var access in new[] { AuthenticationFlowTests.Session().Session.Token, "not-a-token" })
        {
            Assert.Equal(new AuthenticationRefused(AuthenticationFailure.Unavailable), await flow.ReadDevicesAsync(access));
            Assert.Equal(new AuthenticationRefused(AuthenticationFailure.Unavailable), await flow.ReadDevicesAsync(access, "user-key"));
        }

        Assert.Empty(host.Requests);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("user-key")]
    public async Task With_rotation_off_the_button_asks_nothing_and_does_not_show(string? userKey)
    {
        var host = new DeviceHost(Devices()) { Mapped = false };
        var (context, flow, session) = Context(host, sessionID: null);

        var cut = context.Render<SignedInDevicesButton>(p => p
            .Add(x => x.UserKey, userKey).Add(x => x.AdmissionFlow, flow).Add(x => x.AdmissionSession, session));

        // The button reads the session when it first renders; let that finish.
        await cut.InvokeAsync(() => Task.Delay(50));

        Assert.Empty(host.Requests);
        Assert.Empty(cut.FindAll("[data-testid=signed-in-devices-button]"));
    }

    [Fact]
    public async Task Signing_out_every_other_device_stores_this_device_s_new_session()
    {
        var host = new DeviceHost(Devices());
        var store = new RecordingStore();
        store.Writes.Add(AuthenticationFlowTests.Session().Session);
        var flow = new AuthenticationFlow(host.Client(), store.Session);
        var held = store.Read()!;

        Assert.IsType<SessionIssued>(await flow.SignOutOtherDevicesAsync(held.Token, held.RefreshToken));

        Assert.Equal("renewed-refresh", store.Read()!.RefreshToken);
        Assert.Equal(("POST", "/api/identity/v2/sessions/sign-out-others", held.Token), (host.Requests[0].Method, host.Requests[0].Path, host.Requests[0].Credential));
        Assert.Equal("synthetic-refresh", JsonSerializer.Deserialize<SignOutOtherDevicesRequest>(host.Requests[0].Body, ScriptedHttp.Json)!.RefreshToken);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("another-sign-in")]
    public async Task The_answer_does_not_overwrite_what_another_tab_left_stored_meanwhile(string? stored)
    {
        var store = new RecordingStore();
        store.Writes.Add(AuthenticationFlowTests.Session().Session);
        var held = store.Read()!;
        var host = new DeviceHost(Devices())
        {
            // Another tab writes the storage itself, and this one does not hear of it.
            BeforeAnswer = () =>
            {
                store.Writes.Clear();
                if (stored is null) return;
                var session = AuthenticationFlowTests.Session().Session;
                session.RefreshToken = stored;
                store.Writes.Add(session);
            }
        };
        var flow = new AuthenticationFlow(host.Client(), store.Session);

        Assert.IsType<SessionIssued>(await flow.SignOutOtherDevicesAsync(held.Token, held.RefreshToken));

        Assert.Equal(stored, store.Read()?.RefreshToken);
    }

    [Fact]
    public async Task Logging_out_removes_the_session_then_ends_the_device_on_the_host()
    {
        var host = new DeviceHost(Devices());
        var (session, storage) = Session(host);

        await session.LogOutAsync();

        Assert.Null(storage.Read());
        var request = Assert.Single(host.Requests);
        Assert.Equal(("POST", "/api/identity/v2/logout"), (request.Method, request.Path));
        Assert.Equal("synthetic-refresh", JsonSerializer.Deserialize<LogOutRequest>(request.Body, ScriptedHttp.Json)!.RefreshToken);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Logging_out_signs_the_browser_out_whatever_the_host_answers(bool mapped, bool fails)
    {
        var host = new DeviceHost(Devices()) { Mapped = mapped, Fail = fails };
        var (session, storage) = Session(host);

        await session.LogOutAsync();

        Assert.Null(storage.Read());
        Assert.Null(await session.GetTokenAsync());
    }

    [Fact]
    public void Without_the_device_routes_there_is_no_button()
    {
        var host = new DeviceHost(Devices()) { Mapped = false };
        var (context, flow, session) = Context(host);
        var cut = context.Render<SignedInDevicesButton>(p => p.Add(x => x.AdmissionFlow, flow).Add(x => x.AdmissionSession, session));
        cut.WaitForAssertion(() => Assert.Single(host.Requests));
        Assert.Empty(cut.FindAll("[data-testid=signed-in-devices-button]"));
    }

    [Fact]
    public void A_refused_read_shows_no_button()
    {
        var host = new DeviceHost(Devices()) { Refusal = AuthenticationFailure.ClientDenied };
        var (context, flow, session) = Context(host);
        var cut = context.Render<SignedInDevicesButton>(p => p
            .Add(x => x.UserKey, "user-key").Add(x => x.AdmissionFlow, flow).Add(x => x.AdmissionSession, session));
        cut.WaitForAssertion(() => Assert.Single(host.Requests));
        Assert.Empty(cut.FindAll("[data-testid=signed-in-devices-button]"));
    }

    [Fact]
    public void The_button_counts_the_devices_and_opens_them_in_a_dialog_that_counts_again_when_closed()
    {
        var host = new DeviceHost(Devices());
        var (context, flow, session) = Context(host);
        var dialogs = context.Render<MudDialogProvider>();
        var cut = context.Render<SignedInDevicesButton>(p => p.Add(x => x.AdmissionFlow, flow).Add(x => x.AdmissionSession, session));

        cut.WaitForAssertion(() => Assert.Contains("Signed-in devices (3)", cut.Find("[data-testid=signed-in-devices-button]").TextContent));
        Assert.Empty(dialogs.FindAll("[data-testid=signed-in-device]"));

        cut.Find("[data-testid=signed-in-devices-button]").Click();
        dialogs.WaitForAssertion(() => Assert.Equal(3, dialogs.FindAll("[data-testid=signed-in-device]").Count));

        dialogs.Find("[data-testid=signed-in-devices-sign-out-all]").Click();
        dialogs.Find("[data-testid=signed-in-devices-confirm-sign-out-all]").Click();
        dialogs.WaitForAssertion(() => Assert.Single(dialogs.FindAll("[data-testid=signed-in-device]")));

        dialogs.Find(".mud-dialog .mud-button-close").Click();
        dialogs.WaitForAssertion(() => Assert.Empty(dialogs.FindAll("[data-testid=signed-in-device]")));
        cut.WaitForAssertion(() => Assert.Contains("Signed-in devices (1)", cut.Find("[data-testid=signed-in-devices-button]").TextContent));
    }

    [Fact]
    public void A_list_that_cannot_be_read_says_so()
    {
        var host = new DeviceHost(Devices()) { Mapped = false };
        var cut = Panel(host, userKey: null);
        cut.WaitForAssertion(() => Assert.Contains("The service is unavailable.", cut.Find("[data-testid=signed-in-devices-unavailable]").TextContent));
        Assert.Empty(cut.FindAll("[data-testid=signed-in-devices]"));
    }

    [Fact]
    public void The_profile_lists_the_devices_with_this_one_marked_and_no_sign_out_for_it()
    {
        var cut = Panel(new DeviceHost(Devices()), userKey: null);

        var rows = cut.FindAll("[data-testid=signed-in-device]");
        Assert.Equal(3, rows.Count);
        Assert.Contains("This device", rows[0].TextContent);
        Assert.Empty(rows[0].QuerySelectorAll("[data-testid=signed-in-device-sign-out]"));
        Assert.Contains("Microsoft", rows[1].TextContent);
        Assert.Contains("Unknown browser", rows[2].TextContent);
        Assert.Contains("Password", rows[2].TextContent);
        Assert.Equal(2, cut.FindAll("[data-testid=signed-in-device-sign-out]").Count);
        Assert.Contains("Sign out every other device", cut.Find("[data-testid=signed-in-devices-sign-out-all]").TextContent);
    }

    [Fact]
    public void The_profile_signs_out_a_device_only_after_it_is_confirmed()
    {
        var host = new DeviceHost(Devices());
        var cut = Panel(host, userKey: null);

        cut.FindAll("[data-testid=signed-in-device-sign-out]")[0].Click();
        Assert.Single(host.Requests);
        cut.Find("[data-testid=signed-in-device-confirm-sign-out]").Click();

        cut.WaitForAssertion(() => Assert.Contains("The device is signed out.", cut.Find("[data-testid=signed-in-devices-result]").TextContent));
        var signOut = host.Requests.Single(x => x.Path.EndsWith("/sessions/sign-out"));
        Assert.Equal(12, JsonSerializer.Deserialize<SignOutDeviceRequest>(signOut.Body, ScriptedHttp.Json)!.SessionID);
        Assert.Equal(2, cut.FindAll("[data-testid=signed-in-device]").Count);
    }

    [Fact]
    public void The_profile_signs_out_every_other_device()
    {
        var host = new DeviceHost(Devices());
        var cut = Panel(host, userKey: null);

        cut.Find("[data-testid=signed-in-devices-sign-out-all]").Click();
        cut.Find("[data-testid=signed-in-devices-confirm-sign-out-all]").Click();

        cut.WaitForAssertion(() => Assert.Contains("Every other device is signed out.", cut.Find("[data-testid=signed-in-devices-result]").TextContent));
        // It sends the refresh token this browser has stored.
        var signOut = host.Requests.Single(x => x.Path.EndsWith("/sessions/sign-out-others"));
        Assert.Equal("synthetic-refresh", JsonSerializer.Deserialize<SignOutOtherDevicesRequest>(signOut.Body, ScriptedHttp.Json)!.RefreshToken);
        Assert.Single(cut.FindAll("[data-testid=signed-in-device]"));
    }

    [Fact]
    public void An_administrator_without_the_right_sees_the_devices_but_no_sign_out()
    {
        var cut = Panel(new DeviceHost(Devices()), userKey: "user-key", canSignOut: false);

        Assert.Equal(3, cut.FindAll("[data-testid=signed-in-device]").Count);
        Assert.Empty(cut.FindAll("[data-testid=signed-in-device-sign-out]"));
        Assert.Empty(cut.FindAll("[data-testid=signed-in-devices-sign-out-all]"));
    }

    [Fact]
    public void An_administrator_signs_the_user_out_everywhere_after_confirming()
    {
        var host = new DeviceHost(Devices());
        var cut = Panel(host, userKey: "user-key", canSignOut: true);

        cut.Find("[data-testid=signed-in-devices-sign-out-all]").Click();
        Assert.Contains("Sign this user out everywhere?", cut.Find("[data-testid=signed-in-devices-confirm-all]").TextContent);
        cut.Find("[data-testid=signed-in-devices-confirm-sign-out-all]").Click();

        cut.WaitForAssertion(() => Assert.Contains("The user is signed out everywhere.", cut.Find("[data-testid=signed-in-devices-result]").TextContent));
        var everywhere = host.Requests.Single(x => x.Path.EndsWith("/admin/sessions/sign-out-everywhere"));
        Assert.Equal("user-key", JsonSerializer.Deserialize<AdminSignOutEverywhereRequest>(everywhere.Body, ScriptedHttp.Json)!.UserKey);
        Assert.Contains("No device is signed in.", cut.Find("[data-testid=signed-in-devices-empty]").TextContent);
    }

    [Fact]
    public void An_administrator_signs_out_one_device_of_the_user()
    {
        var host = new DeviceHost(Devices());
        var cut = Panel(host, userKey: "user-key", canSignOut: true);

        Assert.Equal(2, cut.FindAll("[data-testid=signed-in-device-sign-out]").Count);
        cut.FindAll("[data-testid=signed-in-device-sign-out]")[1].Click();
        cut.Find("[data-testid=signed-in-device-confirm-sign-out]").Click();

        cut.WaitForAssertion(() => Assert.Contains("The device is signed out.", cut.Find("[data-testid=signed-in-devices-result]").TextContent));
        var request = JsonSerializer.Deserialize<AdminSignOutDeviceRequest>(
            host.Requests.Single(x => x.Path.EndsWith("/admin/sessions/sign-out")).Body, ScriptedHttp.Json)!;
        Assert.Equal(("user-key", 13L), (request.UserKey, request.SessionID));
    }

    [Fact]
    public void A_refused_sign_out_says_why_and_keeps_the_list()
    {
        var host = new DeviceHost(Devices());
        var cut = Panel(host, userKey: "user-key", canSignOut: true);
        host.Refusal = AuthenticationFailure.ClientDenied;

        cut.Find("[data-testid=signed-in-devices-sign-out-all]").Click();
        cut.Find("[data-testid=signed-in-devices-confirm-sign-out-all]").Click();

        cut.WaitForAssertion(() => Assert.Contains("You need the right to edit users", cut.Find("[data-testid=signed-in-devices-result]").TextContent));
        Assert.Equal(3, cut.FindAll("[data-testid=signed-in-device]").Count);
    }

    [Theory]
    [InlineData(null, "The devices could not be signed out.")]
    [InlineData("user-key", "You need the right to edit users")]
    public void A_denied_sign_out_names_the_right_only_to_an_administrator(string? userKey, string message)
    {
        var host = new DeviceHost(Devices());
        var cut = Panel(host, userKey, canSignOut: true);
        host.Refusal = AuthenticationFailure.ClientDenied;

        cut.Find("[data-testid=signed-in-devices-sign-out-all]").Click();
        cut.Find("[data-testid=signed-in-devices-confirm-sign-out-all]").Click();

        cut.WaitForAssertion(() => Assert.Contains(message, cut.Find("[data-testid=signed-in-devices-result]").TextContent));
    }

    [Fact]
    public async Task A_refused_sign_out_of_every_other_device_keeps_the_list_and_the_stored_session()
    {
        var host = new DeviceHost(Devices());
        var cut = Panel(host, userKey: null);
        var session = cut.Instance.AdmissionSession!;
        host.Refusal = AuthenticationFailure.ReauthenticationRequired;

        cut.Find("[data-testid=signed-in-devices-sign-out-all]").Click();
        cut.Find("[data-testid=signed-in-devices-confirm-sign-out-all]").Click();

        cut.WaitForAssertion(() => Assert.Contains("Sign in again, then try again.", cut.Find("[data-testid=signed-in-devices-result]").TextContent));
        Assert.Equal(3, cut.FindAll("[data-testid=signed-in-device]").Count);
        Assert.Equal("synthetic-refresh", (await session.GetTokenAsync())!.RefreshToken);
    }

    private static IRenderedComponent<SignedInDevicesPanel> Panel(DeviceHost host, string? userKey, bool canSignOut = false)
    {
        var (context, flow, session) = Context(host);
        var cut = context.Render<SignedInDevicesPanel>(p => p
            .Add(x => x.UserKey, userKey)
            .Add(x => x.CanSignOut, canSignOut)
            .Add(x => x.AdmissionFlow, flow)
            .Add(x => x.AdmissionSession, session));
        if (host.Mapped && host.Refusal is null)
            cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid=signed-in-devices]")));
        return cut;
    }

    private static (BunitContext Context, AuthenticationFlow Flow, IdentitySession Session) Context(
        DeviceHost host, long? sessionID = 11)
    {
        var context = new BunitContext();
        var store = new RecordingStore();
        store.Writes.Add(AuthenticationFlowTests.Session(sessionID).Session);
        var flow = new AuthenticationFlow(host.Client(), store.Session);
        context.Services.AddShiftBlazor(options => options.ShiftConfiguration = config => config.BaseAddress = "https://identity.invalid");
        context.Services.AddShiftIdentityDashboardBlazor(_ => { });
        context.Services.AddTransient(sp => new ShiftIdentityLocalizer(sp, typeof(ShiftSoftwareLocalization.Identity.Resource)));
        context.AddAuthorization();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        return (context, flow, store.Session);
    }

    // A session on the admission transport whose host is this one, so its log out reaches it.
    private static (IdentitySession Session, MemoryStorage Storage) Session(DeviceHost host)
    {
        var storage = new MemoryStorage(AuthenticationFlowTests.Session().Session);
        var services = new ServiceCollection();
        services.AddSingleton<IIdentityTokenStorage>(storage);
        services.AddIdentityAdmissionSession(_ => host.Client());
        return (services.BuildServiceProvider().GetRequiredService<IdentitySession>(), storage);
    }

    private sealed class MemoryStorage(TokenDTO? token) : IIdentityTokenStorage
    {
        private TokenDTO? token = token;
        public TokenDTO? Read() => token;
        public Task<TokenDTO?> ReadAsync() => Task.FromResult(token);
        public Task WriteAsync(TokenDTO value) { token = value; return Task.CompletedTask; }
        public Task RemoveAsync() { token = null; return Task.CompletedTask; }
    }

    /// <summary>
    /// An Identity host's device routes: mapped or not (404), refusing every request with <see cref="Refusal"/>, or
    /// failing at the connection. A sign-out removes the devices it ends, so the next read shows the change.
    /// </summary>
    private sealed class DeviceHost(List<SignedInDeviceView> devices) : HttpMessageHandler
    {
        public bool Mapped { get; set; } = true;
        public bool Fail { get; set; }
        public Action? BeforeAnswer { get; set; }
        public AuthenticationFailure? Refusal { get; set; }
        public List<(string Method, string Path, string? Credential, string Body)> Requests { get; } = [];
        public HttpClient Client() => new(this) { BaseAddress = new("https://identity.invalid/") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method.Method, path, request.Headers.Authorization?.Parameter, body));
            if (Fail) throw new HttpRequestException("The host is down.");
            if (!Mapped) return new(HttpStatusCode.NotFound);
            BeforeAnswer?.Invoke();
            if (Refusal is { } code) return Answer(new AuthenticationRefused(code), HttpStatusCode.Forbidden);

            var route = path["/api/identity/v2/".Length..];
            AuthOutcome outcome = route switch
            {
                _ when route.StartsWith("sessions") && request.Method == HttpMethod.Get => new SignedInDevicesRead([.. devices]),
                "sessions/sign-out" or "admin/sessions/sign-out" => SignOut(JsonSerializer.Deserialize<JsonElement>(body, ScriptedHttp.Json).GetProperty("sessionID").GetInt64()),
                "sessions/sign-out-others" => Others(),
                "admin/sessions/sign-out-everywhere" => Everywhere(),
                "logout" => new DevicesSignedOut(1),
                _ => throw new InvalidOperationException("Unexpected route " + route)
            };
            return Answer(outcome, HttpStatusCode.OK);
        }

        private DevicesSignedOut SignOut(long id) => new(devices.RemoveAll(x => x.ID == id));

        private SessionIssued Others()
        {
            devices.RemoveAll(x => !x.Current);
            var session = AuthenticationFlowTests.Session(sessionID: 11);
            session.Session.RefreshToken = "renewed-refresh";
            return session;
        }

        private DevicesSignedOut Everywhere()
        {
            var count = devices.Count;
            devices.Clear();
            return new(count);
        }

        private static HttpResponseMessage Answer(AuthOutcome outcome, HttpStatusCode status) =>
            new(status) { Content = JsonContent.Create(outcome) };
    }
}
