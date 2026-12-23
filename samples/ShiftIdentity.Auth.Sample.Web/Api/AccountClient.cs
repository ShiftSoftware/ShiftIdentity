using ShiftSoftware.ShiftEntity.Model;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace ShiftIdentity.Auth.Sample.Web.Api;

/// <summary>
/// The sample API's account endpoints. It keeps the tokens a sign-in answers, sends them with the calls that need them, and
/// gets new ones when they run out.
/// </summary>
public sealed class AccountClient(HttpClient http, ISessionStorage storage, SessionState state)
{
    // The API's clock and this device's differ a little, and a request takes a moment.
    private static readonly TimeSpan RefreshEarly = TimeSpan.FromSeconds(30);

    // Register and sign in. None of these needs a session; the ones that finish start one.

    public Task<Answer<CodeSent>> SendCodeAsync(PhoneOrEmail to, CodePurpose purpose)
    {
        return PostAsync<CodeSent>("codes/send", new { to.Phone, to.Email, Purpose = purpose });
    }

    public async Task<Answer<Registered>> RegisterAsync(Registration x)
    {
        var answer = await PostAsync<Registered>("register", new
        {
            x.Phone,
            x.Email,
            x.Password,
            x.Code,
            x.City,
            x.PreferredLanguage,
            DeviceID = await storage.DeviceIDAsync(),
        });

        await StartAsync(answer.Entity?.Session);

        return answer;
    }

    public async Task<Answer<SignInProgress>> SignInAsync(string identifier, string password)
    {
        return await SignInAsync("login", new
        {
            Identifier = identifier,
            Password = password,
            DeviceID = await storage.DeviceIDAsync(),
        });
    }

    public async Task<Answer<SignInProgress>> SignInWithCodeAsync(PhoneOrEmail sentTo, string code)
    {
        return await SignInAsync("login/code", new
        {
            sentTo.Phone,
            sentTo.Email,
            Code = code,
            DeviceID = await storage.DeviceIDAsync(),
        });
    }

    /// <summary>Goes on with a sign-in that asked for a code of the authenticator.</summary>
    public Task<Answer<SignInProgress>> SignInMfaAsync(string pending, string code)
    {
        return SignInAsync("login/mfa", new { Pending = pending, Code = code });
    }

    /// <summary>Goes on with a sign-in that asked for a new password.</summary>
    public Task<Answer<SignInProgress>> SignInNewPasswordAsync(string pending, string newPassword)
    {
        return SignInAsync("login/password", new { Pending = pending, NewPassword = newPassword });
    }

    public Task<Answer<CodeSent>> ForgotPasswordAsync(PhoneOrEmail to)
    {
        return PostAsync<CodeSent>("password/forgot", to);
    }

    public Task<Answer<Nothing>> ResetPasswordAsync(PhoneOrEmail sentTo, string code, string newPassword)
    {
        return PostAsync<Nothing>("password/reset", new { sentTo.Phone, sentTo.Email, Code = code, NewPassword = newPassword });
    }

    // The signed-in customer.

    public Task<Answer<CustomerProfile>> MeAsync() => SignedInAsync<CustomerProfile>(HttpMethod.Get, "me");

    public Task<Answer<CustomerProfile>> UpdateMeAsync(string? city, string? preferredLanguage)
    {
        return SignedInAsync<CustomerProfile>(HttpMethod.Put, "me", new { City = city, PreferredLanguage = preferredLanguage });
    }

    public Task<Answer<Nothing>> ChangePasswordAsync(string currentPassword, string newPassword)
    {
        return SignedInAsync<Nothing>(
            HttpMethod.Post,
            "password/change",
            new { CurrentPassword = currentPassword, NewPassword = newPassword });
    }

    public Task<Answer<MfaStatus>> MfaStatusAsync() => SignedInAsync<MfaStatus>(HttpMethod.Get, "mfa");

    /// <summary>
    /// Starts adding an authenticator. The customer proves who they are with their password, or with a code of the
    /// authenticator this one replaces.
    /// </summary>
    public Task<Answer<MfaSetup>> SetUpMfaAsync(string? password, string? code)
    {
        return SignedInAsync<MfaSetup>(HttpMethod.Post, "mfa/setup", new { Password = password, Code = code });
    }

    public Task<Answer<MfaStatus>> ActivateMfaAsync(string pending, string code)
    {
        return SignedInAsync<MfaStatus>(HttpMethod.Post, "mfa/activate", new { Pending = pending, Code = code });
    }

    public Task<Answer<MfaStatus>> TurnOffMfaAsync(string code)
    {
        return SignedInAsync<MfaStatus>(HttpMethod.Post, "mfa/turn-off", new { Code = code });
    }

    public Task<Answer<List<Device>>> DevicesAsync() => SignedInAsync<List<Device>>(HttpMethod.Get, "sessions");

    public Task<Answer<Nothing>> SignOutDeviceAsync(string id)
    {
        return SignedInAsync<Nothing>(HttpMethod.Post, "sessions/sign-out", new { ID = id });
    }

    /// <summary>Signs out every other device. This one gets new tokens, so a copy of the old ones is signed out too.</summary>
    public Task<Answer<SessionTokens>> SignOutOthersAsync()
    {
        return storage.LockedAsync(async () =>
        {
            var tokens = await CurrentTokensAsync();

            if (tokens.Entity is not { } current)
                return tokens;

            var answer = await SendAsync<SessionTokens>(
                HttpMethod.Post,
                "sessions/sign-out-others",
                new { current.RefreshToken },
                current.AccessToken);

            if (answer.Entity is { } replaced)
                await storage.WriteAsync(replaced);

            return answer;
        });
    }

    /// <summary>Signs out every device, this one too.</summary>
    public async Task<Answer<Nothing>> SignOutEverywhereAsync()
    {
        var answer = await SignedInAsync<Nothing>(HttpMethod.Post, "sessions/sign-out-all");

        if (answer.Succeeded)
            await EndAsync();

        return answer;
    }

    /// <summary>Signs out here, also when the API cannot be reached: the customer asked for this device to forget them.</summary>
    public async Task SignOutAsync()
    {
        await storage.LockedAsync(async () =>
        {
            if (await storage.ReadAsync() is { } tokens)
                await PostAsync<Nothing>("sign-out", new { tokens.RefreshToken });

            await EndAsync();

            return true;
        });
    }

    private async Task<Answer<SignInProgress>> SignInAsync(string route, object body)
    {
        var answer = await PostAsync<SignInProgress>(route, body);

        await StartAsync(answer.Entity?.Session);

        return answer;
    }

    private async Task StartAsync(SessionTokens? tokens)
    {
        if (tokens is null)
            return;

        await storage.WriteAsync(tokens);

        state.Changed();
    }

    private async Task EndAsync()
    {
        await storage.WriteAsync(null);

        state.Changed();
    }

    // A call with the access token. The API can refuse one before its time, because the session has ended: a refresh then
    // either gets a new one or finds out that there is no session any more. The ready-made endpoints say so with a code,
    // and the sample's own endpoint with ASP.NET Core's 401.
    private async Task<Answer<T>> SignedInAsync<T>(HttpMethod method, string route, object? body = null)
    {
        var tokens = await TokensAsync();

        if (tokens.Entity is not { } current)
            return tokens.Refused<T>();

        var answer = await SendAsync<T>(method, route, body, current.AccessToken);

        if (answer.Status != HttpStatusCode.Unauthorized && !SaysSignInAgain(answer))
            return answer;

        tokens = await TokensAsync(refused: current.AccessToken);

        return tokens.Entity is { } renewed
            ? await SendAsync<T>(method, route, body, renewed.AccessToken)
            : tokens.Refused<T>();
    }

    private async Task<Answer<SessionTokens>> TokensAsync(string? refused = null)
    {
        if (await storage.ReadAsync() is { } tokens && IsGood(tokens, refused))
            return Good(tokens);

        return await storage.LockedAsync(() => CurrentTokensAsync(refused));
    }

    // The stored tokens, renewed when they have run out. The caller has the lock: another tab may have renewed them while
    // this one waited for it, so they are read again here.
    private async Task<Answer<SessionTokens>> CurrentTokensAsync(string? refused = null)
    {
        if (await storage.ReadAsync() is not { } tokens)
        {
            // Signed out in another tab.
            state.Changed();

            return Answer<SessionTokens>.SignedOut();
        }

        if (IsGood(tokens, refused))
            return Good(tokens);

        var answer = await PostAsync<SessionTokens>("token/refresh", new { tokens.RefreshToken });

        if (answer.Entity is { } renewed)
            await storage.WriteAsync(renewed);

        // Only this says the session is over. When the API is busy or cannot be reached, the same token works later.
        if (SaysSignInAgain(answer))
            await EndAsync();

        return answer;
    }

    private static bool SaysSignInAgain(Answer answer) => answer.Code is "SessionUnknown" or "SessionEnded";

    private static bool IsGood(SessionTokens tokens, string? refused)
    {
        return tokens.AccessToken != refused
            && tokens.AccessTokenExpiresAt > DateTimeOffset.UtcNow + RefreshEarly;
    }

    private static Answer<SessionTokens> Good(SessionTokens tokens) => new() { Succeeded = true, Entity = tokens };

    private Task<Answer<T>> PostAsync<T>(string route, object body) => SendAsync<T>(HttpMethod.Post, route, body, null);

    private async Task<Answer<T>> SendAsync<T>(HttpMethod method, string route, object? body, string? accessToken)
    {
        using var request = new HttpRequestMessage(method, $"api/account/{route}");

        if (body is not null)
            request.Content = JsonContent.Create(body, body.GetType());

        if (accessToken is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        try
        {
            using var response = await http.SendAsync(request);

            return Answer<T>.From(response.StatusCode, await BodyAsync<T>(response));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return Answer<T>.Unreachable();
        }
    }

    // A refusal can come without a body, or from something in front of the API with a body of its own.
    private static async Task<ShiftEntityResponse<T>?> BodyAsync<T>(HttpResponseMessage response)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<ShiftEntityResponse<T>>();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }
}
