using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs;

namespace ShiftSoftware.ShiftIdentity.Blazor.Services;

public class ShiftIdentityService
{
    private const string ExchangeRoute = "api/identity/v2/app-code/token";

    private readonly ShiftIdentityBlazorOptions options;
    private readonly NavigationManager navManager;
    private readonly CodeVerifierService codeVerifierService;
    private readonly IdentitySession tokenStore;
    private readonly ShiftIdentityHttpClient http;
    private readonly CodeVerifierStorageService codeVerifierStorage;
    private readonly LoginJsSession? loginJs;

    public ShiftIdentityService(ShiftIdentityBlazorOptions options,
        NavigationManager navManager,
        CodeVerifierService codeVerifierService,
        IdentitySession tokenStore,
        ShiftIdentityHttpClient http,
        CodeVerifierStorageService codeVerifierStorage)
        : this(options, navManager, codeVerifierService, tokenStore, http, codeVerifierStorage, null)
    {
    }

    internal ShiftIdentityService(ShiftIdentityBlazorOptions options,
        NavigationManager navManager,
        CodeVerifierService codeVerifierService,
        IdentitySession tokenStore,
        ShiftIdentityHttpClient http,
        CodeVerifierStorageService codeVerifierStorage,
        LoginJsSession? loginJs)
    {
        this.loginJs = options.UseLoginJs ? loginJs : null;
        this.options = options;
        this.navManager = navManager;
        this.codeVerifierService = codeVerifierService;
        this.tokenStore = tokenStore;
        this.http = http;
        this.codeVerifierStorage = codeVerifierStorage;
    }

    public async Task LoginAsync(string returnUrl="")
    {
        if (loginJs is not null)
        {
            await loginJs.SignInWithPageAsync(returnUrl);
            return;
        }

        var codeChallenge = await codeVerifierService.GenerateCodeChallengeAsync();

        var queryStrings = new Dictionary<string, object?>
        {
            { "AppId", options.AppId },
            { "CodeChallenge", codeChallenge }
        };

        //Add return-url to login page
        if (!string.IsNullOrWhiteSpace(returnUrl))
            queryStrings.Add("ReturnUrl", returnUrl);

        if(options.NoNeedAuthCode)
            queryStrings.Add("NoNeedAuthCode", true);

        var url = $"{(options.FrontEndBaseUrl.EndsWith('/') ? options.FrontEndBaseUrl : options.FrontEndBaseUrl + "/")}{Core.Constants.IdentityRoutePreifix}/Auth/AuthCode";
        var uri = navManager.GetUriWithQueryParameters(url, queryStrings);
        navManager.NavigateTo(uri, true);
    }

    internal async Task GetTokenAsync(Guid authCode, string? returnUrl)
    {
        if (loginJs is not null)
        {
            var signedIn = await loginJs.HandleRedirectAsync();
            navManager.NavigateTo(signedIn ?? "/", signedIn is not null);
            return;
        }

        var codeVerifier = await codeVerifierService.LoadCodeVerifierAsync();

        var session = await ExchangeAsync(authCode, codeVerifier);

        if (session is not null)
        {
            await tokenStore.StoreTokenAsync(session);
            await codeVerifierStorage.RemoveCodeVerifierAsync();
            navManager.NavigateTo("/" + returnUrl, true);
        }
        else
        {
            navManager.NavigateTo("/");
        }
    }

    // Exchanges the code at the Identity host's v2 address. Every answer other than a session sends the user to the
    // start page, as the older address did. A 404 means the Identity host has no such address: stop with an error
    // that says so.
    private async Task<TokenDTO?> ExchangeAsync(Guid authCode, string? codeVerifier)
    {
        var request = new ExchangeAppCodeRequest(options.AppId, authCode, codeVerifier ?? "");

        using var response = await http.PostAsJsonAsync(ExchangeRoute, request);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw IdentityHostUpgradeRequiredException.At(http, ExchangeRoute);
        }

        try
        {
            var outcome = await response.Content.ReadFromJsonAsync<AuthOutcome>();

            return response.IsSuccessStatusCode && outcome is SessionIssued issued ? issued.Session : null;
        }
        catch (Exception error) when (error is JsonException or NotSupportedException)
        {
            // An answer that is not the API's JSON, such as a gateway page while the host restarts.
            return null;
        }
    }
}
