using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using ShiftSoftware.ShiftIdentity.Blazor;

namespace ShiftSoftware.ShiftIdentity.Dashboard.Blazor.Services
{
    public class AuthService
    {
        private readonly IdentitySession storageService;

        // The other services are kept in the signature for hosts that build this service themselves.
        public AuthService(
            HttpService httpService,
            IdentitySession storageService,
            
            AuthenticationStateProvider? authStateProvider,
            NavigationManager navManager,
            HttpClient http,
            ShiftIdentityDashboardBlazorOptions? options = null)
        {
            this.storageService = storageService;
        }

        public async Task LogOutAsync()
        {
            await storageService.RemoveTokenAsync();
        }
    }
}
