using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;

namespace ShiftSoftware.ShiftIdentity.Auth.Flows;

/// <summary>How the provider's return went.</summary>
public enum AuthProviderReturnStatus
{
    /// <summary>The provider said who the person is.</summary>
    Proven = 1,

    /// <summary>The time of the sign-in passed.</summary>
    Expired = 2,

    /// <summary>The person cancelled, the provider refused, or its answer is not one to this sign-in.</summary>
    Refused = 3,

    /// <summary>The provider could not be reached. The person starts again.</summary>
    Unavailable = 4,
}

/// <summary>What the provider's return says.</summary>
/// <param name="Status">How it went.</param>
/// <param name="Identity">The person, as the provider knows them; null with another status than <see cref="AuthProviderReturnStatus.Proven"/>.</param>
public sealed record AuthProviderReturn(AuthProviderReturnStatus Status, ProviderIdentity? Identity = null);

/// <summary>
/// What the browser carries to the provider and back, encrypted. A host that needs more derives from it. It is written as JSON,
/// and a sign-in may start on one version of the host and come back to the next: add to it, and rename nothing.
/// </summary>
/// <param name="Challenge">The challenge of the app that started the sign-in. Only its verifier completes it.</param>
/// <param name="Nonce">The nonce the ID token must carry.</param>
/// <param name="Verifier">This host's own PKCE verifier for the provider.</param>
/// <param name="ExpiresAt">When the sign-in ends, in seconds since 1970.</param>
/// <param name="Client">The client of the host it was started for.</param>
/// <param name="Provider">The provider it was started for, so one provider's return is no good at another's address.</param>
public record AuthProviderState(string Challenge, string Nonce, string Verifier, long ExpiresAt, string Client, AuthProvider Provider);

/// <summary>
/// Sign-in with Google or Microsoft by redirect (the OAuth 2.0 authorization code flow with PKCE), for every kind of host: the
/// browser goes to the provider with an encrypted state, comes back with a code, and the host redeems the code for who the person
/// is. ShiftIdentity's own sign-in and the ready-made endpoints both run it.
/// </summary>
/// <remarks>
/// It stores nothing and knows no account: which one the person reaches is the host's, and so is the address the browser goes to
/// afterwards.
/// </remarks>
/// <typeparam name="TState">What the browser carries.</typeparam>
public abstract class AuthProviderRedirectFlow<TState>
    where TState : AuthProviderState
{
    // A provider's code and our own state are shorter. Anything longer is not theirs, or not ours.
    private const int LongestCode = 4096;
    private const int LongestState = 2048;

    private const string Purpose = "ProviderSignIn.v1";

    private readonly AuthMaterialProtector protector;

    /// <param name="protector">The host's key, which the state is encrypted with.</param>
    protected AuthProviderRedirectFlow(AuthMaterialProtector protector)
    {
        ArgumentNullException.ThrowIfNull(protector);

        this.protector = protector.CreateProtector(Purpose);
    }

    /// <summary>How long the person has at the provider.</summary>
    protected static TimeSpan Lifetime { get; } = TimeSpan.FromMinutes(10);

    /// <summary>The time now.</summary>
    protected abstract DateTimeOffset Now { get; }

    /// <summary>The client of this host. A state that was made for another one is refused.</summary>
    protected abstract string Client { get; }

    /// <summary>
    /// Reads the state of a return; null when it is not one of this host's, or when it was started for another client or another
    /// provider. One whose time has passed is still answered: <see cref="RedeemAsync"/> says so.
    /// </summary>
    /// <param name="provider">The provider whose address the browser came back to.</param>
    /// <param name="state">The state as it came back.</param>
    public TState? Read(AuthProvider provider, string? state)
    {
        if (state is not { Length: > 0 and <= LongestState })
            return null;

        try
        {
            var plain = protector.Unprotect(WebEncoders.Base64UrlDecode(state));

            try
            {
                var read = JsonSerializer.Deserialize<TState>(plain);

                return read is not null && read.Client == Client && read.Provider == provider && IsChallenge(read.Challenge)
                    ? read
                    : null;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
        catch (Exception e) when (e is CryptographicException or FormatException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Redeems the provider's code. The provider is asked only when the return can still be good.</summary>
    /// <param name="tokens">The provider's token endpoint.</param>
    /// <param name="state">What the sign-in started with.</param>
    /// <param name="code">The provider's code.</param>
    /// <param name="error">The provider's error, or null.</param>
    /// <param name="redirectUri">The address the browser came back to, the same as when it started.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<AuthProviderReturn> RedeemAsync(IProviderTokenClient tokens, TState state, string? code, string? error, string redirectUri,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(state);

        if (Now >= DateTimeOffset.FromUnixTimeSeconds(state.ExpiresAt))
            return new(AuthProviderReturnStatus.Expired);

        // The person cancelled, or the provider refused: there is nothing to redeem.
        if (error is not null || code is not { Length: > 0 and <= LongestCode })
            return new(AuthProviderReturnStatus.Refused);

        ProviderIdentity? identity;

        try
        {
            identity = await tokens.RedeemAsync(code, state.Verifier, redirectUri, state.Nonce, cancellationToken);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException or InvalidOperationException)
        {
            return new(AuthProviderReturnStatus.Unavailable);
        }

        return identity is null
            ? new(AuthProviderReturnStatus.Refused)
            : new(AuthProviderReturnStatus.Proven, identity);
    }

    /// <summary>Encrypts a state, for the address the browser goes to.</summary>
    protected string Write(TState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        var plain = JsonSerializer.SerializeToUtf8Bytes(state);

        try
        {
            return WebEncoders.Base64UrlEncode(protector.Protect(plain));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private static bool IsChallenge(string? challenge) => challenge is not null && Regex.IsMatch(challenge, CodeChallengeFormat.Challenge);
}
