using Microsoft.AspNetCore.Components;
using ShiftSoftware.ShiftIdentity.Blazor.Services;

namespace ShiftSoftware.ShiftIdentity.Blazor.Components;

[Route("/Auth/Token")]
public class Token : ComponentBase
{
    [Inject]
    ShiftIdentityService ShiftIdentityService { get; set; } = default!;

    protected override Task OnInitializedAsync() => ShiftIdentityService.GetTokenAsync();
}
