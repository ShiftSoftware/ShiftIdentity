using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using ShiftSoftware.ShiftIdentity.Blazor.Services;
using ShiftSoftware.ShiftIdentity.Core.Localization;

namespace ShiftSoftware.ShiftIdentity.Blazor.Components;

[Route("/Auth/Token")]
[AllowAnonymous]
public class Token : ComponentBase
{
    [Inject]
    ShiftIdentityService ShiftIdentityService { get; set; } = default!;

    [Inject]
    ShiftIdentityLocalizer Loc { get; set; } = default!;

    [SupplyParameterFromQuery]
    private string? ReturnUrl { get; set; }

    private string? failure;

    protected override async Task OnInitializedAsync() => failure = await ShiftIdentityService.GetTokenAsync();

    // This package has no component library. The classes are MudBlazor's, which the apps load.
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        if (failure is null) return;

        builder.OpenElement(0, "div");
        builder.AddAttribute(1, "role", "alert");
        builder.AddAttribute(2, "style", "text-align:center;padding:48px 16px");
        if (failure == ShiftIdentityService.WindowNotNeeded)
        {
            builder.AddContent(3, Loc[failure]);
            builder.CloseElement();
            return;
        }
        builder.OpenElement(3, "h1");
        builder.AddAttribute(4, "class", "mud-typography mud-typography-h5");
        builder.AddContent(5, Loc["We couldn't sign you in."]);
        builder.CloseElement();
        builder.OpenElement(6, "p");
        builder.AddAttribute(7, "class", "mud-typography mud-typography-body1");
        builder.AddAttribute(8, "style", "margin:8px 0 24px");
        builder.AddContent(9, Loc[failure]);
        builder.CloseElement();
        builder.OpenElement(10, "button");
        builder.AddAttribute(11, "type", "button");
        builder.AddAttribute(12, "class", "mud-button-root mud-button mud-button-filled mud-button-filled-primary mud-button-filled-size-medium");
        builder.AddAttribute(13, "onclick", EventCallback.Factory.Create<MouseEventArgs>(this, () => ShiftIdentityService.LoginAsync(ReturnUrl ?? "")));
        builder.AddContent(14, Loc["Try again"]);
        builder.CloseElement();
        builder.CloseElement();
    }
}
