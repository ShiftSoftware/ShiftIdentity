using Microsoft.Extensions.Logging;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;
using ShiftSoftware.ShiftIdentity.Auth.Challenges;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Codes;

/// <summary>The phone and email codes behind one door. Registered only while the host sends either.</summary>
internal sealed class CodeServices
{
    private readonly PhoneCodes? phone;
    private readonly EmailCodes? email;
    private readonly ILogger<CodeServices> logger;
    private readonly AuthAnswers answers;

    public CodeServices(PhoneCodes? phone, EmailCodes? email, ILogger<CodeServices> logger, AuthAnswers answers)
    {
        this.phone = phone;
        this.email = email;
        this.logger = logger;
        this.answers = answers;
    }

    /// <summary>Whether the host sends codes to this kind of identifier.</summary>
    public bool Sends(AuthIdentifierKind kind)
    {
        return kind switch
        {
            AuthIdentifierKind.Phone => phone is not null,
            AuthIdentifierKind.Email => email is not null,
            _ => false,
        };
    }

    /// <summary>Sends a code, or refuses. The answer does not say whether one was delivered.</summary>
    /// <param name="to">Where to send it.</param>
    /// <param name="purpose">What it is for.</param>
    /// <param name="deliver">False when no account is there for it: all but the message happens.</param>
    /// <param name="message">What the host passes to its provider.</param>
    /// <param name="address">The caller's address.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<CodeSentResponse> SendAsync(
        AuthDestination to,
        string purpose,
        bool deliver,
        object? message,
        string? address,
        CancellationToken cancellationToken)
    {
        var (refusal, resendAfter, expiresAt) = await TrySendAsync(to, purpose, deliver, message, address, cancellationToken);

        if (refusal is { } code)
            throw answers.RefuseSend(code, resendAfter);

        return new()
        {
            ResendAfter = resendAfter!.Value,
            ExpiresAt = expiresAt!.Value,
        };
    }

    /// <summary>Checks a code and uses it up. Null when it was right, and the refusal otherwise; a wrong one stays counted.</summary>
    public async Task<AuthResultCode?> CheckAsync(AuthDestination from, string purpose, string code, CancellationToken cancellationToken)
    {
        if (from.Kind == AuthIdentifierKind.Phone)
            return AuthResultCodes.Of((await phone!.CheckAsync(purpose, from.Value, code, cancellationToken)).Status);

        return AuthResultCodes.Of((await email!.CheckAsync(purpose, from.Value, code, cancellationToken)).Status);
    }

    private async Task<(AuthResultCode? Refusal, DateTimeOffset? ResendAfter, DateTimeOffset? ExpiresAt)> TrySendAsync(
        AuthDestination to,
        string purpose,
        bool deliver,
        object? message,
        string? address,
        CancellationToken cancellationToken)
    {
        try
        {
            if (to.Kind == AuthIdentifierKind.Phone)
            {
                var sent = await phone!.SendAsync(
                    new(purpose, to.Value) { Address = address, Context = message, Deliver = deliver },
                    cancellationToken);

                return (AuthResultCodes.Of(sent.Status), sent.ResendAfter, sent.ExpiresAt);
            }

            var mailed = await email!.SendAsync(
                new(purpose, to.Value) { Address = address, Context = message, Deliver = deliver },
                cancellationToken);

            return (AuthResultCodes.Of(mailed.Status), mailed.ResendAfter, mailed.ExpiresAt);
        }
        catch (Exception exception) when (exception is not (PhoneCodeUnavailableException or EmailCodeUnavailableException)
            && !cancellationToken.IsCancellationRequested)
        {
            // The host's provider failed. The answer is the one of a provider that says so, and the cause is in the log.
            logger.LogError(exception, "A code for {Purpose} could not be sent.", purpose);

            return (AuthResultCode.SendFailed, null, null);
        }
    }
}
