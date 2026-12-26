using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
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

        await StartAsync(answer.Body?.Session);

        return answer;
    }

    public async Task<Answer<Progress>> SignInAsync(string phoneOrEmail, string password)
    {
        var verifier = NewVerifier();

        return await SignedInWithAsync(verifier, PostAsync<Progress>("login", new
        {
            Username = phoneOrEmail,
            Password = password,
            CodeChallenge = ChallengeOf(verifier),
            DeviceID = await storage.DeviceIDAsync(),
        }));
    }

    public async Task<Answer<Progress>> SignInWithCodeAsync(PhoneOrEmail sentTo, string code)
    {
        var verifier = NewVerifier();

        return await SignedInWithAsync(verifier, PostAsync<Progress>("login/code", new
        {
            sentTo.Phone,
            sentTo.Email,
            Code = code,
            CodeChallenge = ChallengeOf(verifier),
            DeviceID = await storage.DeviceIDAsync(),
        }));
    }

    /// <summary>
    /// Starts a sign-in with Google or Microsoft, and answers the address to open in the browser. The browser comes back to the
    /// sign-in page, which completes it.
    /// </summary>
    /// <param name="provider"><c>google</c> or <c>microsoft</c>.</param>
    /// <param name="returnTo">The page to open after the sign-in, or null.</param>
    public async Task<Answer<ProviderRedirect>> StartProviderAsync(string provider, string? returnTo)
    {
        var verifier = NewVerifier();
        var answer = await PostAsync<ProviderRedirect>($"providers/{provider}/start", new { CodeChallenge = ChallengeOf(verifier) });

        if (answer.Succeeded)
            await storage.KeepStartedAsync(new(provider, verifier, returnTo));

        return answer;
    }

    /// <summary>The sign-in that this tab started, when the browser is back; null when it started none.</summary>
    public ValueTask<StartedSignIn?> TakeStartedAsync() => storage.TakeStartedAsync();

    /// <summary>Completes a sign-in with Google or Microsoft, with the handle the browser came back with.</summary>
    public async Task<Answer<Progress>> CompleteProviderAsync(StartedSignIn started, string handle)
    {
        return await SignedInWithAsync(started.Verifier, PostAsync<Progress>($"providers/{started.Provider}/complete", new
        {
            Handle = handle,
            CodeVerifier = started.Verifier,
            DeviceID = await storage.DeviceIDAsync(),
        }));
    }

    /// <summary>Goes on with a sign-in that asked for a code of the authenticator.</summary>
    public Task<Answer<Progress>> SignInMfaAsync(NextStep step, string code)
    {
        return SignedInWithAsync(step.Verifier, ContinueAsync("login/mfa", step, new { CodeVerifier = step.Verifier, Code = code }));
    }

    /// <summary>Goes on with a sign-in that asked for a new password.</summary>
    public Task<Answer<Progress>> SignInNewPasswordAsync(NextStep step, string newPassword)
    {
        return SignedInWithAsync(
            step.Verifier,
            ContinueAsync("password-change/complete", step, new { CodeVerifier = step.Verifier, NewPassword = newPassword }));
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

    public Task<Answer<Me>> MeAsync() => SignedInAsync<Me>(HttpMethod.Get, "me");

    public Task<Answer<Me>> UpdateMeAsync(string? city, string? preferredLanguage)
    {
        return SignedInAsync<Me>(HttpMethod.Put, "me", new { City = city, PreferredLanguage = preferredLanguage });
    }

    // A change of the password or of the authenticator is a few requests: the first one starts it, each next one gives what
    // the last answer asked for, and the last one ends every session. This device gets a new one with it.

    /// <summary>
    /// Starts changing the password, with the current one. The step after it is the new password, or first a code when the
    /// customer has an authenticator.
    /// </summary>
    public async Task<Answer<Progress>> StartPasswordChangeAsync(string currentPassword)
    {
        var started = await StartStepsAsync("password-change", verifier => new { CodeChallenge = ChallengeOf(verifier) });

        return started.Body?.Challenge is { } step
            ? await ContinueAsync("password-change/password", step, new { CodeVerifier = step.Verifier, CurrentPassword = currentPassword })
            : started;
    }

    /// <summary>Gives a code of the authenticator, when the change asks for one.</summary>
    public Task<Answer<Progress>> ProvePasswordChangeAsync(NextStep step, string code)
    {
        return ContinueAsync("password-change/mfa", step, new { CodeVerifier = step.Verifier, Code = code });
    }

    public Task<Answer<Progress>> CompletePasswordChangeAsync(NextStep step, string newPassword)
    {
        return ReplaceSessionAsync(_ =>
            ContinueAsync("password-change/complete", step, new { CodeVerifier = step.Verifier, NewPassword = newPassword }));
    }

    public Task<Answer<MfaStatus>> MfaStatusAsync() => SignedInAsync<MfaStatus>(HttpMethod.Get, "mfa");

    /// <summary>Starts adding a first authenticator, with the password. The step after it has the new authenticator.</summary>
    public async Task<Answer<Progress>> SetUpMfaAsync(string password)
    {
        var started = await StartStepsAsync("mfa/start", verifier => new { CodeChallenge = ChallengeOf(verifier), Replace = false });

        return started.Body?.Challenge is { } step
            ? await ContinueAsync("mfa/password", step, new { CodeVerifier = step.Verifier, CurrentPassword = password })
            : started;
    }

    /// <summary>Starts putting another authenticator in place of the customer's, with a code of the one they have.</summary>
    public async Task<Answer<Progress>> ReplaceMfaAsync(string code)
    {
        var started = await StartStepsAsync("mfa/start", verifier => new { CodeChallenge = ChallengeOf(verifier), Replace = true });

        return started.Body?.Challenge is { } step
            ? await ContinueAsync("mfa/existing", step, new { CodeVerifier = step.Verifier, Code = code })
            : started;
    }

    /// <summary>Turns the new authenticator on, with its first code.</summary>
    public Task<Answer<Progress>> ConfirmMfaAsync(NextStep step, string code)
    {
        return ReplaceSessionAsync(_ => ContinueAsync("mfa/confirm", step, new { CodeVerifier = step.Verifier, Code = code }));
    }

    public Task<Answer<Progress>> TurnOffMfaAsync(string code)
    {
        return ReplaceSessionAsync(x => SendAsync<Progress>(HttpMethod.Post, "mfa/turn-off", new { Code = code }, Bearer(x)));
    }

    public Task<Answer<DeviceList>> DevicesAsync() => SignedInAsync<DeviceList>(HttpMethod.Get, "sessions");

    public Task<Answer<SignedOut>> SignOutDeviceAsync(long id)
    {
        return SignedInAsync<SignedOut>(HttpMethod.Post, "sessions/sign-out", new { SessionID = id });
    }

    /// <summary>Signs out every other device. This one gets new tokens, so a copy of the old ones is signed out too.</summary>
    public Task<Answer<Progress>> SignOutOthersAsync()
    {
        return ReplaceSessionAsync(x =>
            SendAsync<Progress>(HttpMethod.Post, "sessions/sign-out-others", new { x.RefreshToken }, Bearer(x)));
    }

    /// <summary>Signs out every device, this one too.</summary>
    public async Task<Answer<SignedOut>> SignOutEverywhereAsync()
    {
        var answer = await SignedInAsync<SignedOut>(HttpMethod.Post, "sessions/sign-out-all");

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
                await PostAsync<SignedOut>("sign-out", new { tokens.RefreshToken });

            await EndAsync();

            return true;
        });
    }

    // A screen without a keyboard. It asks for a code and shows it, and somebody approves it on a phone.

    public Task<Answer<ScreenCodes>> StartScreenAsync() => PostAsync<ScreenCodes>("device/authorize", new { ClientId = "lobby-screen" });

    /// <summary>
    /// The screen asks whether its code was approved. Then it is signed in; until then <see cref="Answer.Error"/> says what to do
    /// next.
    /// </summary>
    public async Task<Answer<Progress>> AskForScreenAsync(ScreenCodes codes)
    {
        var answer = await PostAsync<Progress>("device/token", new { codes.DeviceCode });

        await StartAsync(answer.Body?.Tokens);

        return answer;
    }

    /// <summary>Which screen shows a code, for the phone.</summary>
    public Task<Answer<Screen>> FindScreenAsync(string userCode)
    {
        return SendAsync<Screen>(HttpMethod.Get, "device/" + Uri.EscapeDataString(userCode), null, null);
    }

    public Task<Answer<Screen>> DenyScreenAsync(string userCode) => PostAsync<Screen>("device/deny", new { UserCode = userCode });

    /// <summary>Signs the screen in with a phone or an email and its password. This device does not sign in with it.</summary>
    public Task<Answer<Screen>> ApproveScreenAsync(string userCode, string phoneOrEmail, string password)
    {
        return PostAsync<Screen>("device/approve", new { UserCode = userCode, Username = phoneOrEmail, Password = password });
    }

    /// <summary>Signs the screen in as the customer who is signed in here.</summary>
    public Task<Answer<Screen>> ApproveScreenAsync(string userCode)
    {
        return SignedInAsync<Screen>(HttpMethod.Post, "device/approve-signed-in", new { UserCode = userCode });
    }

    // The app makes a verifier for each sign-in or change, and starts with its hash.

    private static string NewVerifier() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    private static string ChallengeOf(string verifier) => Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    // An answer that finishes a sign-in starts the session here.
    private async Task<Answer<Progress>> SignedInWithAsync(string verifier, Task<Answer<Progress>> request)
    {
        var answer = Proven(await request, verifier);

        await StartAsync(answer.Body?.Tokens);

        return answer;
    }

    private async Task<Answer<Progress>> StartStepsAsync(string route, Func<string, object> body)
    {
        var verifier = NewVerifier();
        var answer = await SignedInAsync<Progress>(HttpMethod.Post, route, body(verifier));

        return Proven(await OrSignInAgainAsync(answer), verifier);
    }

    private async Task<Answer<Progress>> ContinueAsync(string route, NextStep step, object body)
    {
        var answer = await SendAsync<Progress>(HttpMethod.Post, route, body, new("Operation", step.Handle));

        return Proven(answer, step.Verifier);
    }

    // The next step is proven with the same verifier.
    private static Answer<Progress> Proven(Answer<Progress> answer, string verifier)
    {
        if (answer.Body?.Challenge is { } step)
            step.Verifier = verifier;

        return answer;
    }

    // A call that ends this session and answers the one that goes on. No other tab renews the old one meanwhile.
    private Task<Answer<Progress>> ReplaceSessionAsync(Func<StoredTokens, Task<Answer<Progress>>> send)
    {
        return storage.LockedAsync(async () =>
        {
            var tokens = await CurrentTokensAsync();

            if (tokens.Body is not { } current)
                return tokens.Refused<Progress>();

            var answer = await OrSignInAgainAsync(await send(current));

            if (answer.Body?.Tokens is { } replaced)
                await storage.WriteAsync(StoredTokens.Of(replaced));

            return answer;
        });
    }

    // A step without a handle is one that only a new sign-in gives: the customer owes a new password since.
    private async Task<Answer<Progress>> OrSignInAgainAsync(Answer<Progress> answer)
    {
        if (answer.Body?.Challenge is not { Handle: null })
            return answer;

        await EndAsync();

        return Answer<Progress>.SignedOut();
    }

    private async Task StartAsync(SessionTokens? tokens)
    {
        if (tokens is null)
            return;

        await storage.WriteAsync(StoredTokens.Of(tokens));

        state.Changed();
    }

    private async Task EndAsync()
    {
        await storage.WriteAsync(null);

        state.Changed();
    }

    // A call with the access token. The API can refuse one before its time, because the session has ended: a refresh then
    // either gets a new one or finds out that there is no session any more.
    private async Task<Answer<T>> SignedInAsync<T>(HttpMethod method, string route, object? body = null)
        where T : class
    {
        var tokens = await TokensAsync();

        if (tokens.Body is not { } current)
            return tokens.Refused<T>();

        var answer = await SendAsync<T>(method, route, body, Bearer(current));

        if (!answer.SaysSignInAgain)
            return answer;

        tokens = await TokensAsync(refused: current.AccessToken);

        return tokens.Body is { } renewed
            ? await SendAsync<T>(method, route, body, Bearer(renewed))
            : tokens.Refused<T>();
    }

    private async Task<Answer<StoredTokens>> TokensAsync(string? refused = null)
    {
        if (await storage.ReadAsync() is { } tokens && IsGood(tokens, refused))
            return Answer<StoredTokens>.Good(HttpStatusCode.OK, tokens);

        return await storage.LockedAsync(() => CurrentTokensAsync(refused));
    }

    // The stored tokens, renewed when they have run out. The caller has the lock: another tab may have renewed them while
    // this one waited for it, so they are read again here.
    private async Task<Answer<StoredTokens>> CurrentTokensAsync(string? refused = null)
    {
        if (await storage.ReadAsync() is not { } tokens)
        {
            // Signed out in another tab.
            state.Changed();

            return Answer<StoredTokens>.SignedOut();
        }

        if (IsGood(tokens, refused))
            return Answer<StoredTokens>.Good(HttpStatusCode.OK, tokens);

        var answer = await OrSignInAgainAsync(await PostAsync<Progress>("token/refresh", new { tokens.RefreshToken }));

        if (answer.Body?.Tokens is { } renewed)
        {
            tokens = StoredTokens.Of(renewed);

            await storage.WriteAsync(tokens);

            return Answer<StoredTokens>.Good(HttpStatusCode.OK, tokens);
        }

        // Only this says the session is over. When the API is busy or cannot be reached, the same token works later.
        if (answer.SaysSignInAgain)
            await EndAsync();

        return answer.Refused<StoredTokens>();
    }

    private static bool IsGood(StoredTokens tokens, string? refused)
    {
        return tokens.AccessToken != refused
            && tokens.AccessTokenExpiresAt > DateTimeOffset.UtcNow + RefreshEarly;
    }

    private static AuthenticationHeaderValue Bearer(StoredTokens tokens) => new("Bearer", tokens.AccessToken);

    private Task<Answer<T>> PostAsync<T>(string route, object body)
        where T : class
    {
        return SendAsync<T>(HttpMethod.Post, route, body, null);
    }

    private async Task<Answer<T>> SendAsync<T>(HttpMethod method, string route, object? body, AuthenticationHeaderValue? authorization)
        where T : class
    {
        using var request = new HttpRequestMessage(method, $"api/account/{route}");

        if (body is not null)
            request.Content = JsonContent.Create(body, body.GetType());

        request.Headers.Authorization = authorization;

        try
        {
            using var response = await http.SendAsync(request);

            // A page of something in front of the API is no answer of the API, whatever its status.
            if (response.IsSuccessStatusCode && await BodyAsync<T>(response) is { } answer)
                return Answer<T>.Good(response.StatusCode, answer);

            return Answer<T>.Bad(response.StatusCode, response.IsSuccessStatusCode ? null : await BodyAsync<Refusal>(response));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return Answer<T>.Unreachable();
        }
    }

    // A refusal can come without a body, or from something in front of the API with a body of its own.
    private static async Task<T?> BodyAsync<T>(HttpResponseMessage response)
        where T : class
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }
}
