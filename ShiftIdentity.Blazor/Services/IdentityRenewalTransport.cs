using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Core.Enums;

namespace ShiftSoftware.ShiftIdentity.Blazor.Services;

// Unanswered: the Identity host gave no answer that decides anything (no connection, 503, a page that is not the API's
// JSON, or an unclear release check). The session stays, and the app is not told that the user signed out.
internal sealed record IdentityRenewalResult(
    TokenDTO? Token = null,
    bool Remove = false,
    bool KeepCurrentAccess = false,
    bool Unanswered = false);

internal abstract class IdentityRenewalTransport
{
    internal virtual TokenDTO? Readable(TokenDTO? token) => token;
    internal virtual void ValidateForStorage(TokenDTO token) { }
    internal abstract Task<IdentityRenewalResult> RenewAsync(string refreshToken);

    // Asks the Identity host to end the device that holds this refresh token. Best effort: the session is already
    // removed from the browser, and a host that keeps no device list has nothing to end.
    internal virtual Task LogOutAsync(string refreshToken) => Task.CompletedTask;
}

internal sealed class AdmissionIdentityRenewalTransport(HttpClient http) : IdentityRenewalTransport
{
    private const string Route = "api/identity/v2/refresh";
    private const string LogOutRoute = "api/identity/v2/logout";

    // How long a log out waits for the host before the app goes on: the user is signed out of this browser either way.
    internal static readonly TimeSpan LogOutWait = TimeSpan.FromSeconds(3);

    // An address that an Identity host has only from the release of this package on. See HostRunsThisReleaseAsync.
    private const string ReleaseCheckRoute = "api/identity/v2/app-code/token";

    internal override TokenDTO? Readable(TokenDTO? token) => IsSession(token) ? token : null;
    internal override void ValidateForStorage(TokenDTO token)
    {
        if (!IsSession(token)) throw new ArgumentException("Only a current ordinary v2 session can be stored.", nameof(token));
    }

    internal override async Task LogOutAsync(string refreshToken)
    {
        using var wait = new CancellationTokenSource(LogOutWait);
        try
        {
            // A 404 is a host that keeps no device list (refresh tokens are not rotated): nothing to end.
            using var response = await http.PostAsJsonAsync(LogOutRoute, new LogOutRequest(refreshToken), wait.Token);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or OperationCanceledException or NotSupportedException)
        {
        }
    }

    internal override async Task<IdentityRenewalResult> RenewAsync(string refreshToken)
    {
        try
        {
            using var response = await http.PostAsJsonAsync(Route, new RenewSessionRequest(refreshToken));

            // An Identity host without this address runs an older release, or its authority is off. Renewing again
            // cannot help, and the session may still be good on an upgraded host: stop with an error that says so.
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                throw IdentityHostUpgradeRequiredException.At(http, Route);
            }

            var result = await response.Content.ReadFromJsonAsync<AuthOutcome>();

            if (response.IsSuccessStatusCode && result is SessionIssued session && IsSession(session.Session))
            {
                return new(session.Session);
            }

            // The host cannot renew now (503). The session stays, and a later renewal asks again.
            if (result is AuthenticationRefused { Code: AuthenticationFailure.Unavailable })
            {
                return new(KeepCurrentAccess: true, Unanswered: true);
            }

            // An answer that is not a refusal, for example a step that the account now owes. The session cannot be renewed
            // here. It stays, and when its access token runs out, the app is told, so the user can sign in and take the step.
            if (result is not AuthenticationRefused)
            {
                return new(KeepCurrentAccess: true);
            }

            // A definite refusal ends the session, but only when it comes from a host on this release. An Identity host
            // on an older release also has this address when its authority is on, and it refuses the session of every
            // app. Ending the session then would sign the user out of every app that shares it, again and again.
            if (!await HostRunsThisReleaseAsync())
            {
                return new(KeepCurrentAccess: true, Unanswered: true);
            }

            return new(Remove: true, KeepCurrentAccess: true);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or NotSupportedException or TaskCanceledException)
        {
            // No answer, or an answer that is not the API's JSON (a gateway page while the host restarts).
            return new(KeepCurrentAccess: true, Unanswered: true);
        }
    }

    // Sends an empty code exchange to an address that only this release has. This release refuses it at once as an
    // invalid request (400), before it reads or changes anything. An older release answers 404: the app then stops with
    // the upgrade error, and the session stays. Any other answer tells nothing, so the session stays until a later
    // renewal asks again.
    private async Task<bool> HostRunsThisReleaseAsync()
    {
        var empty = new ExchangeAppCodeRequest("", Guid.Empty, "");

        using var response = await http.PostAsJsonAsync(ReleaseCheckRoute, empty);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw IdentityHostUpgradeRequiredException.At(http, ReleaseCheckRoute);
        }

        return response.StatusCode == HttpStatusCode.BadRequest;
    }

    // Structural validation only. The API verifies signatures, client context and current authority.
    private static bool IsSession(TokenDTO? value)
    {
        if (value is null || value.Flow != AuthPurpose.None || string.IsNullOrWhiteSpace(value.RefreshToken) ||
            value.TokenLifeTimeInSeconds is not (> 0 and <= 900)) return false;
        try
        {
            var token = new JsonWebToken(value.Token);
            return token.GetClaim("shift_schema").Value == "2" && token.GetClaim("shift_purpose").Value == "access" &&
                token.ValidTo > DateTime.UtcNow;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return false; }
    }
}
