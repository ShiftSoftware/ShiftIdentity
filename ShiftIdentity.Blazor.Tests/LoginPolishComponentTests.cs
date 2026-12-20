using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using ShiftSoftware.ShiftBlazor.Extensions;
using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftIdentity.Blazor.Services;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Core.Localization;
using ShiftSoftware.ShiftIdentity.Dashboard.Blazor.Extensions;
using ShiftSoftware.ShiftIdentity.Dashboard.Blazor.Pages.Auth;
using ShiftSoftware.ShiftIdentity.Dashboard.Blazor.Pages.UserManager;
using Xunit;

namespace ShiftIdentity.Blazor.Tests;

[Trait("Category", "Ui")]
public sealed class LoginPolishComponentTests
{
    [Fact]
    public async Task Login_client_trims_username_without_changing_case_internal_spaces_or_password()
    {
        using var transport = new Transport() { Success = true };
        await using var context = Context(transport, out _);
        var request = new LoginDTO { Username = " \tSynthetic  User\r\n", Password = "  Synthetic password 39!\t" };
        await context.Services.GetRequiredService<AuthenticationFlow>().LoginAsync(request.Username, request.Password);
        using var body = JsonDocument.Parse(Assert.Single(transport.Bodies));
        Assert.Equal("Synthetic  User", body.RootElement.GetProperty("username").GetString());
        Assert.Equal(request.Password, body.RootElement.GetProperty("password").GetString());
        Assert.Equal(" \tSynthetic  User\r\n", request.Username);
    }

    private static BunitContext Context(Transport transport, out RecordingStore store)
    {
        var context = new BunitContext();
        store = new();
        var http = new HttpClient(transport) { BaseAddress = new("https://identity.invalid/api/") };
        context.Services.AddSingleton(http); context.Services.AddSingleton(store.Session);
        context.Services.AddSingleton(new AuthenticationFlow(new HttpClient(transport) { BaseAddress = new("https://identity.invalid/") }, store.Session));
        context.Services.AddShiftBlazor(options => options.ShiftConfiguration = c => c.BaseAddress = "https://identity.invalid");
        context.Services.AddShiftIdentityDashboardBlazor(_ => { });
        context.Services.AddTransient(sp => new ShiftIdentityLocalizer(sp, typeof(ShiftSoftwareLocalization.Identity.Resource)));
        context.AddAuthorization(); context.JSInterop.Mode = JSRuntimeMode.Loose;
        return context;
    }

    private sealed class Transport : HttpMessageHandler
    {
        public bool Success, Unavailable, Disconnected;
        public AuthenticationStep? Step;
        public Task? Wait;
        public List<string> Bodies { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            if (Wait is not null) await Wait;
            if (Disconnected) throw new HttpRequestException("server-private-detail");
            if (request.RequestUri!.AbsolutePath.EndsWith("password-reset/request"))
                return new(HttpStatusCode.OK) { Content = JsonContent.Create<AuthOutcome>(new SecurityDeliveryRequested()) };
            var status = Unavailable ? HttpStatusCode.ServiceUnavailable : Success || Step is not null ? HttpStatusCode.OK : HttpStatusCode.BadRequest;
            AuthOutcome outcome = Unavailable ? new AuthenticationRefused(AuthenticationFailure.Unavailable)
                : Success ? AuthenticationFlowTests.Session() : Step is { } step
                    ? new ChallengeRequired(new(step, step is AuthenticationStep.EmailVerification or AuthenticationStep.MfaRecovery ? null : "synthetic-operation",
                        DateTimeOffset.UtcNow.AddMinutes(5), step == AuthenticationStep.PasswordChange ? AuthenticationOperationPurpose.PasswordChange
                            : step == AuthenticationStep.NewMfa ? AuthenticationOperationPurpose.MfaEnrollment : AuthenticationOperationPurpose.Login,
                        step == AuthenticationStep.NewMfa ? new("JBSWY3DPEHPK3PXP", "otpauth://totp/synthetic",
                            "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\"><path d=\"M0 0h10v10z\"/></svg>") : null))
                    : new AuthenticationRefused(AuthenticationFailure.InvalidProof);
            return new(status) { Content = JsonContent.Create(outcome) };
        }
    }
}
