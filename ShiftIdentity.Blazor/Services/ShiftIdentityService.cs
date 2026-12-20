using Microsoft.AspNetCore.Components;

namespace ShiftSoftware.ShiftIdentity.Blazor.Services;

public class ShiftIdentityService
{
    private readonly NavigationManager navManager;
    private readonly LoginJsSession loginJs;

    internal ShiftIdentityService(NavigationManager navManager, LoginJsSession loginJs)
    {
        this.navManager = navManager;
        this.loginJs = loginJs;
    }

    public Task LoginAsync(string returnUrl = "") => loginJs.SignInWithPageAsync(returnUrl);

    internal async Task GetTokenAsync()
    {
        var signedIn = await loginJs.HandleRedirectAsync();
        navManager.NavigateTo(signedIn ?? "/", signedIn is not null);
    }
}
