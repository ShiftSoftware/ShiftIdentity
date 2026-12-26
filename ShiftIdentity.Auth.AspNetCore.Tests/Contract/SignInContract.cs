using OtpNet;
using System.Buffers.Text;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests.Contract;

/// <summary>
/// What a sign-in and everything after it answers, on ShiftIdentity's own server and on a server that has the endpoints of
/// ShiftIdentity.Auth.AspNetCore. Both run the same requests and are compared with one record, <c>sign-in-contract.txt</c>:
/// the status codes, the headers that matter, and the names, the order and the types of the fields. One client, such as
/// Login JS, therefore works with both.
/// </summary>
/// <remarks>
/// <para>
/// This file and the record are built into the test projects of both servers. ShiftIdentity's answers are the ones to
/// follow: the record is made there, and the endpoints of the package are changed to it.
/// </para>
/// <para>
/// A server may have fields of its own beside the shared ones. It names them in <see cref="OwnFields"/>, so nothing else
/// that differs goes unseen. Each run writes what it got to <c>sign-in-contract.actual.txt</c> beside the binaries.
/// </para>
/// </remarks>
public abstract partial class SignInContract
{
    private static readonly string[] Headers = ["Cache-Control", "Referrer-Policy"];

    private readonly StringBuilder record = new();

    private readonly string verifier = NewVerifier();

    private byte[] secret = [];

    /// <summary>A password that every server accepts as a new one.</summary>
    protected const string Password = "A current synthetic phrase 41!";

    private const string SecondPassword = "Another synthetic phrase 52!";
    private const string ThirdPassword = "A third synthetic phrase 63!";

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The server's client, whose relative addresses start at the auth routes.</summary>
    protected abstract HttpClient Client { get; }

    /// <summary>The sign-in name of the one account, which has <see cref="Password"/> and no authenticator.</summary>
    protected abstract string Username { get; }

    /// <summary>The fields only this server has: the name, or the name of the object it is in, a dot and the name.</summary>
    protected abstract IReadOnlyCollection<string> OwnFields { get; }

    protected abstract DateTimeOffset Now { get; }

    protected abstract void Advance(TimeSpan time);

    /// <summary>Asks the account for a new password at its next sign-in, as an administrator does.</summary>
    protected abstract Task RequireNewPasswordAsync();

    /// <summary>Stops the account, or lets it sign in again.</summary>
    protected abstract Task SetActiveAsync(bool active);

    /// <summary>The one kind of device the server knows. Its codes work for 10 minutes, and it polls every 5 seconds.</summary>
    protected const string DeviceClient = "contract-screen";

    /// <summary>Lets the account be signed in on a device, where an administrator decides that.</summary>
    protected abstract Task AllowDeviceAsync();

    /// <summary>The page the browser goes to after the provider, the same on every server.</summary>
    protected const string ReturnPage = "https://identity.invalid/Identity/login";

    /// <summary>
    /// Signs the person of the account's email in at Google, whose address the server gave, and answers the address that Google sends
    /// the browser back to.
    /// </summary>
    protected abstract string SignInAtGoogle(string url);

    protected async Task CheckAsync()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Contract");

        try
        {
            await RefusalsAsync();
            await SessionsAsync();
            await PasswordChangeAsync();
            await AuthenticatorAsync();
            await OwedPasswordAsync();
            await StoppedAccountAsync();
            await LogOutAsync();
            await DeviceAsync();
            await WaitedAsync();
            await ProviderAsync();
        }
        finally
        {
            // Also when an answer was so different that the requests after it could not be sent.
            await File.WriteAllTextAsync(Path.Combine(folder, "sign-in-contract.actual.txt"), Recorded(), Ct);
        }

        var expected = await File.ReadAllTextAsync(Path.Combine(folder, "sign-in-contract.txt"), Ct);

        Assert.Equal(expected.ReplaceLineEndings("\n"), Recorded());
    }

    private string Recorded() => record.ToString().ReplaceLineEndings("\n");

    private async Task RefusalsAsync()
    {
        Section("REFUSALS");

        await PostAsync("nothing in it", "login", new { });
        await PostAsync("no code challenge", "login", new { Username, Password });
        await PostAsync("a code challenge that is not one", "login", new { Username, Password, CodeChallenge = "abc" });
        await PostAsync("a wrong password", "login", LoginWith("wrong"));
        await PostAsync("nobody", "login", new { Username = "nobody", Password, CodeChallenge = Challenge });

        foreach (var route in new[] { "refresh", "logout" })
        {
            await PostAsync("nothing in it", route, new { });
            await PostAsync("a wrong token", route, new { RefreshToken = "nonsense" });
        }

        foreach (var route in new[] { "mfa", "sessions" })
        {
            await GetAsync("nobody signed in", route);
            await GetAsync("a wrong token", route, "nonsense");
        }

        // What a signed-in person sends, without a sign-in: the request is looked at first.
        foreach (var (route, body) in new (string, object)[]
        {
            ("mfa/start", new { CodeChallenge = Challenge, Replace = false }),
            ("mfa/turn-off", new { Code = "123456" }),
            ("password-change", new { CodeChallenge = Challenge }),
            ("sessions/sign-out", new { SessionID = 1 }),
            ("sessions/sign-out-others", new { RefreshToken = "nonsense" }),
        })
        {
            await PostAsync("nothing in it", route, new { });
            await PostAsync("nobody signed in", route, body);
            await PostAsync("a wrong token", route, body, bearer: "nonsense");
        }

        // What continues something: the handle is looked at first.
        foreach (var route in new[]
        {
            "login/mfa", "operations/cancel", "mfa/password", "mfa/existing", "mfa/confirm",
            "password-change/password", "password-change/mfa", "password-change/complete",
        })
        {
            await PostAsync("no handle", route, new { });
            await PostAsync("a wrong handle", route, new { }, handle: "nonsense");
        }
    }

    private async Task SessionsAsync()
    {
        Section("SESSIONS");

        var first = await SignInAsync(Password);

        // The list is in the order the devices were last seen.
        Advance(TimeSpan.FromSeconds(1));

        var second = await SignInAsync(Password);

        await GetAsync("no authenticator", "mfa", first.Access);

        var devices = Get(await GetAsync("two devices", "sessions", first.Access), "Devices");
        var other = devices.EnumerateArray().Single(x => !Get(x, "Current").GetBoolean());

        await PostAsync("no such device", "sessions/sign-out", new { SessionID = 999_999 }, bearer: first.Access);
        await PostAsync("the other one", "sessions/sign-out", new { SessionID = Get(other, "ID").GetInt64() }, bearer: first.Access);
        await PostAsync("once more", "sessions/sign-out", new { SessionID = Get(other, "ID").GetInt64() }, bearer: first.Access);
        await PostAsync("the signed-out device", "refresh", new { RefreshToken = second.Refresh });

        await SignInAsync(Password);
        await PostAsync("a wrong refresh token", "sessions/sign-out-others", new { RefreshToken = "nonsense" }, bearer: first.Access);

        first = SessionOf(await PostAsync("the others", "sessions/sign-out-others", new { RefreshToken = first.Refresh }, bearer: first.Access));

        first = SessionOf(await PostAsync("renewed", "refresh", new { RefreshToken = first.Refresh }));

        await GetAsync("one device", "sessions", first.Access);
    }

    private async Task PasswordChangeAsync()
    {
        Section("A NEW PASSWORD");

        var other = await SignInAsync(Password);
        var before = await SignInAsync(Password);
        var step = await PostAsync("started", "password-change", new { CodeChallenge = Challenge }, bearer: before.Access);

        await ContinueAsync("nothing in it", "password-change/password", step, new { }, verifier: null);
        await ContinueAsync("no verifier", "password-change/password", step, new { CurrentPassword = Password }, verifier: null);
        await ContinueAsync("another verifier", "password-change/password", step, new { CurrentPassword = Password }, NewVerifier());
        await ContinueAsync("the step after it", "password-change/complete", step, new { NewPassword = SecondPassword });
        await ContinueAsync("a handle of a password change", "login/mfa", step, new { Code = "123456" });
        await ContinueAsync("a wrong password", "password-change/password", step, new { CurrentPassword = "wrong" });

        step = await ContinueAsync("the password", "password-change/password", step, new { CurrentPassword = Password });

        await ContinueAsync("too short", "password-change/complete", step, new { NewPassword = "short" });
        await ContinueAsync("the same", "password-change/complete", step, new { NewPassword = Password });

        var after = SessionOf(await ContinueAsync("changed", "password-change/complete", step, new { NewPassword = SecondPassword }));

        await PostAsync("the old password", "login", LoginWith(Password));
        await GetAsync("a token from before", "mfa", before.Access);
        await PostAsync("a token from before", "refresh", new { RefreshToken = before.Refresh });
        await GetAsync("another device", "mfa", other.Access);
        await PostAsync("another device", "refresh", new { RefreshToken = other.Refresh });
        await PostAsync("another device, once more", "refresh", new { RefreshToken = other.Refresh });
        await GetAsync("the new token", "mfa", after.Access);

        step = await PostAsync("started, to give it up", "password-change", new { CodeChallenge = Challenge }, bearer: after.Access);

        await ContinueAsync("another verifier", "operations/cancel", step, new { }, NewVerifier());
        await ContinueAsync("given up", "operations/cancel", step, new { });
    }

    private async Task AuthenticatorAsync()
    {
        Section("AN AUTHENTICATOR");

        var session = await SignInAsync(SecondPassword);

        await PostAsync("another one, without one", "mfa/start", new { CodeChallenge = Challenge, Replace = true }, bearer: session.Access);
        await PostAsync("without one", "mfa/turn-off", new { Code = "123456" }, bearer: session.Access);

        var step = await PostAsync("started", "mfa/start", new { CodeChallenge = Challenge, Replace = false }, bearer: session.Access);

        await ContinueAsync("a wrong password", "mfa/password", step, new { CurrentPassword = "wrong" });
        await ContinueAsync("a handle of a first authenticator", "mfa/existing", step, new { Code = "123456" });

        step = await ContinueAsync("the password", "mfa/password", step, new { CurrentPassword = SecondPassword });
        secret = SecretOf(step);

        await ContinueAsync("a code that is not one", "mfa/confirm", step, new { Code = "abc" });
        await ContinueAsync("a wrong code", "mfa/confirm", step, new { Code = WrongCode() });

        session = SessionOf(await ContinueAsync("the first code", "mfa/confirm", step, new { Code = NextCode() }));

        await GetAsync("with one", "mfa", session.Access);
        await PostAsync("a first one, with one", "mfa/start", new { CodeChallenge = Challenge, Replace = false }, bearer: session.Access);

        // The sign-in has a step more.
        step = await PostAsync("the password", "login", LoginWith(SecondPassword));

        await ContinueAsync("a code that is not one", "login/mfa", step, new { Code = "abc" });
        await ContinueAsync("a wrong code", "login/mfa", step, new { Code = WrongCode() });
        await ContinueAsync("another verifier", "login/mfa", step, new { Code = "123456" }, NewVerifier());
        await ContinueAsync("a handle of a sign-in", "password-change/mfa", step, new { Code = "123456" });

        session = SessionOf(await ContinueAsync("the code", "login/mfa", step, new { Code = NextCode() }));

        // So has a new password.
        step = await PostAsync("started, with an authenticator", "password-change", new { CodeChallenge = Challenge }, bearer: session.Access);
        step = await ContinueAsync("the password, with an authenticator", "password-change/password", step, new { CurrentPassword = SecondPassword });

        await ContinueAsync("a wrong code", "password-change/mfa", step, new { Code = WrongCode() });

        step = await ContinueAsync("the code", "password-change/mfa", step, new { Code = NextCode() });
        session = SessionOf(await ContinueAsync("changed, with an authenticator", "password-change/complete", step, new { NewPassword = ThirdPassword }));

        // Another one in its place.
        step = await PostAsync("another one", "mfa/start", new { CodeChallenge = Challenge, Replace = true }, bearer: session.Access);

        await ContinueAsync("a wrong code", "mfa/existing", step, new { Code = WrongCode() });

        step = await ContinueAsync("the code", "mfa/existing", step, new { Code = NextCode() });
        secret = SecretOf(step);
        session = SessionOf(await ContinueAsync("the first code of the other", "mfa/confirm", step, new { Code = NextCode() }));

        await PostAsync("a wrong code", "mfa/turn-off", new { Code = WrongCode() }, bearer: session.Access);
        await PostAsync("the code", "mfa/turn-off", new { Code = NextCode() }, bearer: session.Access);
    }

    private async Task OwedPasswordAsync()
    {
        Section("A PASSWORD THAT MUST BE CHANGED");

        var session = await SignInAsync(ThirdPassword);

        await RequireNewPasswordAsync();

        // Signed in already: only a new sign-in gives the step.
        await PostAsync("signed in already", "mfa/start", new { CodeChallenge = Challenge, Replace = false }, bearer: session.Access);
        await PostAsync("signed in already", "refresh", new { RefreshToken = session.Refresh });

        var step = await PostAsync("the password", "login", LoginWith(ThirdPassword));

        await ContinueAsync("too short", "password-change/complete", step, new { NewPassword = "short" });
        await ContinueAsync("changed", "password-change/complete", step, new { NewPassword = Password });
        await PostAsync("the new password", "login", LoginWith(Password));
    }

    private async Task StoppedAccountAsync()
    {
        Section("AN ACCOUNT THAT IS STOPPED");

        var session = await SignInAsync(Password);
        var step = await PostAsync("started", "password-change", new { CodeChallenge = Challenge }, bearer: session.Access);

        await SetActiveAsync(false);

        await PostAsync("the password", "login", LoginWith(Password));
        await PostAsync("a wrong password", "login", LoginWith("wrong"));
        await PostAsync("signed in already", "refresh", new { RefreshToken = session.Refresh });
        await PostAsync("signed in already, once more", "refresh", new { RefreshToken = session.Refresh });
        await GetAsync("signed in already", "mfa", session.Access);
        await ContinueAsync("started already", "password-change/password", step, new { CurrentPassword = Password });

        await SetActiveAsync(true);
    }

    private async Task LogOutAsync()
    {
        Section("SIGNING OUT");

        var session = await SignInAsync(Password);

        await PostAsync("signed out", "logout", new { RefreshToken = session.Refresh });
        await PostAsync("once more", "logout", new { RefreshToken = session.Refresh });
        await PostAsync("the signed-out device", "refresh", new { RefreshToken = session.Refresh });
    }

    private async Task DeviceAsync()
    {
        Section("A DEVICE WITHOUT A KEYBOARD");

        await PostAsync("nothing in it", "device/authorize", new { });
        await PostAsync("an unknown device", "device/authorize", new { ClientId = "nobody" });
        await PostAsync("nothing in it", "device/token", new { });
        await PostAsync("a wrong code", "device/token", new { DeviceCode = "nonsense" });
        await GetAsync("a code nobody shows", "device/BBBB-BBBB");
        await PostAsync("nothing in it", "device/approve", new { });
        await PostAsync("a code nobody shows", "device/approve", ApproveWith("BBBB-BBBB", Password));
        await PostAsync("nothing in it", "device/deny", new { });
        await PostAsync("a code nobody shows", "device/deny", new { UserCode = "BBBB-BBBB" });

        await AllowDeviceAsync();

        var (device, shown) = await StartDeviceAsync();

        await PollAsync("the code it shows", shown);
        await PollAsync("waiting", device);
        await PollAsync("too soon", device);
        await GetAsync("waiting", "device/" + shown);
        await PostAsync("a wrong password", "device/approve", ApproveWith(shown, "wrong"));
        await PostAsync("approved", "device/approve", ApproveWith(shown, Password));
        await PostAsync("once more", "device/approve", ApproveWith(shown, Password));
        await PostAsync("too late", "device/deny", new { UserCode = shown });
        await GetAsync("approved", "device/" + shown);

        var session = SessionOf(await PollAsync("approved", device));

        await PollAsync("once more", device);
        await GetAsync("used", "device/" + shown);
        await GetAsync("the device", "mfa", session.Access);
        await PostAsync("the device", "refresh", new { RefreshToken = session.Refresh });

        (device, shown) = await StartDeviceAsync();

        await PostAsync("denied", "device/deny", new { UserCode = shown });
        await GetAsync("denied", "device/" + shown);
        await PollAsync("denied", device);

        (device, shown) = await StartDeviceAsync();

        await PostAsync("approved", "device/approve", ApproveWith(shown, Password));
        await SetActiveAsync(false);
        await PollAsync("the account is stopped", device);
        await SetActiveAsync(true);

        (device, shown) = await StartDeviceAsync();

        Advance(TimeSpan.FromMinutes(10));

        await PollAsync("expired", device);
        await PollAsync("expired, once more", device);

        (_, shown) = await StartDeviceAsync();

        Advance(TimeSpan.FromMinutes(10));

        await PostAsync("expired", "device/approve", ApproveWith(shown, Password));
    }

    private object ApproveWith(string userCode, string password) => new { UserCode = userCode, Username, Password = password };

    private async Task<(string Device, string Shown)> StartDeviceAsync()
    {
        var started = await PostAsync("started", "device/authorize", new { ClientId = DeviceClient });

        return (Get(started, "DeviceCode").GetString()!, Get(started, "UserCode").GetString()!);
    }

    private Task<JsonElement> PollAsync(string name, string deviceCode) => PostAsync(name, "device/token", new { DeviceCode = deviceCode });

    private async Task WaitedAsync()
    {
        Section("A STEP THAT WAITED TOO LONG");

        var session = await SignInAsync(Password);
        var step = await PostAsync("started", "password-change", new { CodeChallenge = Challenge }, bearer: session.Access);

        Advance(TimeSpan.FromMinutes(30));

        await ContinueAsync("too late", "password-change/password", step, new { CurrentPassword = Password });
    }

    // Last: the person at Google proves the email, and an account that never did so loses its password with it.
    //
    // Two things are not the same on both servers, and are not here. ShiftIdentity stores what the handle is for, so it works once;
    // the package's is good for its five minutes. And ShiftIdentity finds the account at the browser's return, where it refuses one
    // that is stopped; the package finds it when the app completes.
    private async Task ProviderAsync()
    {
        Section("SIGNING IN WITH GOOGLE");

        await PostAsync("nothing in it", "providers/google/start", new { });
        await PostAsync("a code challenge that is not one", "providers/google/start", new { CodeChallenge = "abc" });
        await PostAsync("nothing in it", "providers/google/complete", new { });
        await PostAsync("a wrong handle", "providers/google/complete", CompleteWith("nonsense"));

        const string Callback = "providers/google/callback";

        await ReturnAsync("nothing in it", Callback);
        await ReturnAsync("a wrong state", Callback + "?code=x&state=nonsense");

        var url = await StartProviderAsync();
        var state = Uri.EscapeDataString(HttpUtility.ParseQueryString(new Uri(url).Query)["state"]!);

        await ReturnAsync("the person cancelled", $"{Callback}?error=access_denied&state={state}");
        await ReturnAsync("a code that is not one", $"{Callback}?code=nonsense&state={state}");

        var handle = await ReturnAsync("the person signed in", SignInAtGoogle(url));

        await PostAsync("another verifier", "providers/google/complete", new { Handle = handle, CodeVerifier = NewVerifier() });

        var session = SessionOf(await PostAsync("completed", "providers/google/complete", CompleteWith(handle!)));

        await GetAsync("signed in", "mfa", session.Access);
        await PostAsync("signed in", "refresh", new { RefreshToken = session.Refresh });

        handle = await ReturnAsync("the person signed in", SignInAtGoogle(await StartProviderAsync()));

        Advance(TimeSpan.FromMinutes(5));

        await PostAsync("completed too late", "providers/google/complete", CompleteWith(handle!));

        url = await StartProviderAsync();

        Advance(TimeSpan.FromMinutes(10));

        await ReturnAsync("too late", SignInAtGoogle(url));
    }

    private object CompleteWith(string handle) => new { Handle = handle, CodeVerifier = verifier };

    private async Task<string> StartProviderAsync()
    {
        return Get(await PostAsync("started", "providers/google/start", new { CodeChallenge = Challenge }), "Url").GetString()!;
    }

    // The browser at the address of the provider's return, and the handle in the address it is sent on to.
    private async Task<string?> ReturnAsync(string name, string address)
    {
        using var response = await Client.GetAsync(address, Ct);

        var location = response.Headers.Location?.ToString() ?? "";
        var parts = location.Split("#google=");

        record.Append($"GET providers/google/callback: {name} -> {(int)response.StatusCode} [{HeadersOf(response)}]\n");
        record.Append($"  {(parts.Length == 2 ? parts[0] + "#google=<text>" : location)}\n");

        return parts.Length == 2 ? Uri.UnescapeDataString(parts[1]) : null;
    }

    private string Challenge => Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static string NewVerifier() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    private object LoginWith(string password) => new { Username, Password = password, CodeChallenge = Challenge };

    private async Task<(string Access, string Refresh)> SignInAsync(string password)
    {
        return SessionOf(await PostAsync("signed in", "login", LoginWith(password)));
    }

    // A code works once, so each one is of a later period than the last.
    private string NextCode()
    {
        Advance(TimeSpan.FromSeconds(30));

        return new Totp(secret).ComputeTotp(Now.UtcDateTime);
    }

    private string WrongCode()
    {
        var near = Enumerable.Range(-3, 7).Select(x => new Totp(secret).ComputeTotp(Now.AddSeconds(30 * x).UtcDateTime)).ToHashSet();

        return Enumerable.Range(0, 10).Select(x => new string((char)('0' + x), 6)).First(x => !near.Contains(x));
    }

    private static byte[] SecretOf(JsonElement step)
    {
        return Base32Encoding.ToBytes(Get(Get(Get(step, "Challenge"), "NewAuthenticator"), "Secret").GetString());
    }

    private static (string Access, string Refresh) SessionOf(JsonElement answer)
    {
        if (answer.EnumerateObject().Any(x => x.Name == "Continuation"))
            answer = Get(answer, "Continuation");

        var session = Get(answer, "Session");

        return (Get(session, "Token").GetString()!, Get(session, "RefreshToken").GetString()!);
    }

    private static JsonElement Get(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out var value) ? value : throw new KeyNotFoundException($"No member '{name}' in {element}.");
    }

    private void Section(string title)
    {
        record.Append($"{(record.Length == 0 ? "" : "\n")}{title}\n\n");
    }

    private Task<JsonElement> GetAsync(string name, string route, string? bearer = null)
    {
        return SendAsync(name, HttpMethod.Get, route, null, bearer is null ? null : new("Bearer", bearer));
    }

    private Task<JsonElement> PostAsync(string name, string route, object body, string? bearer = null, string? handle = null)
    {
        AuthenticationHeaderValue? authorization = (bearer, handle) switch
        {
            ({ } token, _) => new("Bearer", token),
            (_, { } value) => new("Operation", value),
            _ => null,
        };

        return SendAsync(name, HttpMethod.Post, route, JsonSerializer.Serialize(body, body.GetType()), authorization);
    }

    private Task<JsonElement> ContinueAsync(string name, string route, JsonElement step, object body)
    {
        return ContinueAsync(name, route, step, body, verifier);
    }

    private Task<JsonElement> ContinueAsync(string name, string route, JsonElement step, object body, string? verifier)
    {
        var fields = JsonSerializer.SerializeToNode(body, body.GetType())!.AsObject();

        if (verifier is not null)
            fields["CodeVerifier"] = verifier;

        return PostAsync(name, route, fields, handle: Get(Get(step, "Challenge"), "Handle").GetString());
    }

    private async Task<JsonElement> SendAsync(
        string name,
        HttpMethod method,
        string route,
        string? body,
        AuthenticationHeaderValue? authorization)
    {
        using var request = new HttpRequestMessage(method, route);

        request.Headers.Authorization = authorization;

        if (body is not null)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await Client.SendAsync(request, Ct);

        var text = await response.Content.ReadAsStringAsync(Ct);

        // The code of a device is in the address, and another one each time.
        var address = method == HttpMethod.Get && route.StartsWith("device/", StringComparison.Ordinal) ? "device/{code}" : route;

        record.Append($"{method} {address}: {name} -> {(int)response.StatusCode} [{HeadersOf(response)}] {response.Content.Headers.ContentType}\n");

        if (text.Length == 0)
            return default;

        var answer = JsonDocument.Parse(text).RootElement.Clone();

        record.Append($"  {Shape(answer, "")}\n");

        return answer;
    }

    private static string HeadersOf(HttpResponseMessage response)
    {
        return string.Join("; ", Headers
            .Where(response.Headers.Contains)
            .Select(x => $"{x}: {string.Join(", ", response.Headers.GetValues(x))}"));
    }

    // The names, their order and their types. A value only where it is one of a few: tokens, handles and times differ.
    private string Shape(JsonElement value, string name) => value.ValueKind switch
    {
        JsonValueKind.Object => $"{{{string.Join(", ", SharedFieldsOf(value, name).Select(x => $"{x.Name}: {Shape(x.Value, x.Name)}"))}}}",
        JsonValueKind.Array => $"[{string.Join(", ", value.EnumerateArray().Select(x => Shape(x, name)))}]",
        JsonValueKind.String => name is "kind" or "Error" ? $"\"{value.GetString()}\"" : Moment().IsMatch(value.GetString()!) ? "<time>" : "<text>",
        JsonValueKind.Number => name is "ID" || name.EndsWith("Seconds", StringComparison.Ordinal) ? "<number>" : value.GetRawText(),
        // ShiftIdentity says false of every email. The package says whether the account has proven it.
        JsonValueKind.True or JsonValueKind.False when name is "IsVerified" => "<true or false>",
        _ => value.GetRawText(),
    };

    private IEnumerable<JsonProperty> SharedFieldsOf(JsonElement value, string name)
    {
        return value.EnumerateObject().Where(x => !OwnFields.Contains(x.Name) && !OwnFields.Contains($"{name}.{x.Name}"));
    }

    [GeneratedRegex(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?(\+00:00|Z)$")]
    private static partial Regex Moment();
}
