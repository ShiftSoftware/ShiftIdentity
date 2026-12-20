using Microsoft.AspNetCore.Components.Authorization;
using System.Security.Claims;

namespace ShiftIdentity.Auth.Sample.Web.Api;

/// <summary>
/// Whether a customer is signed in here, for the router and the pages. Only the API decides what they may do: this decides
/// which page is shown.
/// </summary>
public sealed class SessionState(ISessionStorage storage) : AuthenticationStateProvider
{
    public override Task<AuthenticationState> GetAuthenticationStateAsync() => ReadAsync();

    /// <summary>The customer signed in, or is signed out.</summary>
    public void Changed() => NotifyAuthenticationStateChanged(ReadAsync());

    private async Task<AuthenticationState> ReadAsync()
    {
        var signedIn = await storage.ReadAsync() is { } tokens
            && (tokens.RefreshTokenExpiresAt is not { } end || end > DateTimeOffset.UtcNow);

        return new(new(signedIn ? new ClaimsIdentity("session") : new ClaimsIdentity()));
    }
}
