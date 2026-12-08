using Bunit;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftBlazor.Extensions;
using ShiftSoftware.ShiftIdentity.Blazor;
using ShiftSoftware.ShiftIdentity.Blazor.Services;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.Localization;
using ShiftSoftware.ShiftIdentity.Dashboard.Blazor.Extensions;
using ShiftSoftware.ShiftIdentity.Dashboard.Blazor.Pages.Auth;
using ShiftSoftware.ShiftIdentity.Dashboard.Blazor.Pages.UserManager;
using Xunit;

namespace ShiftIdentity.Blazor.Tests;

[Trait("Category", "Ui")]
public sealed class PasswordChangeComponentTests
{
    [Fact]
    public async Task Current_password_and_confirmation_are_validated_by_the_existing_change_form()
    {
        var store = new RecordingStore(); var calls = 0;
        var transport = new ScriptedHttp(async request =>
        {
            if (++calls == 1) return Challenge(AuthenticationStep.Password);
            var proof = await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<PasswordChangeProofRequest>(request.Content!);
            Assert.Equal("the current password", proof!.CurrentPassword);
            return Challenge(AuthenticationStep.PasswordChange);
        });
        using var context = Context(store, transport, out var flow);
        await flow.BeginPasswordChangeAsync("access");
        var cut = context.Render<ChangePasswordForm>(p => p.Add(x => x.AdmissionFlow, flow));
        cut.Find("input").Input("the current password"); await Submit(cut);
        Assert.Contains(NewPasswordPolicy.Guidance, cut.Markup);
        cut.FindAll("input")[0].Input("A long new synthetic password"); cut.FindAll("input")[1].Input("does not match");
        await cut.InvokeAsync(async () => Assert.False(await cut.FindComponent<EditForm>().Instance.EditContext!.ValidateAsync()));
        Assert.Equal(2, calls); Assert.Empty(store.Writes);
    }

    private static ChallengeRequired Challenge(AuthenticationStep step) =>
        new(new(step, "opaque", DateTimeOffset.UtcNow.AddMinutes(5), AuthenticationOperationPurpose.PasswordChange));
    private static BunitContext Context(RecordingStore store, ScriptedHttp transport, out AuthenticationFlow flow)
    {
        var context = new BunitContext(); var http = transport.Client(); flow = new(http, store.Session);
        context.Services.AddSingleton(http); context.Services.AddSingleton(store); context.Services.AddSingleton(store.Session);
        context.Services.AddShiftBlazor(options => options.ShiftConfiguration = config => config.BaseAddress = "https://identity.invalid");
        context.Services.AddShiftIdentityDashboardBlazor(_ => { });
        context.Services.AddTransient(sp => new ShiftIdentityLocalizer(sp, typeof(ShiftSoftwareLocalization.Identity.Resource)));
        context.AddAuthorization(); context.JSInterop.Mode = JSRuntimeMode.Loose; return context;
    }
    private static Task Submit<T>(IRenderedComponent<T> cut) where T : class, Microsoft.AspNetCore.Components.IComponent => FormSubmission.SubmitAsync(cut);
}
