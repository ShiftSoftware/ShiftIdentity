using ShiftSoftware.ShiftIdentity.Auth.Challenges;

namespace ShiftIdentity.Auth.Sample.Codes;

/// <summary>
/// Stands in for the host's SMS and email services: it writes the code to the log, for a developer to read there. A real
/// sender never logs a code, because whoever reads the log could then sign in as the customer.
/// </summary>
public class LogCodeSender(ILogger<LogCodeSender> logger) : IPhoneCodeProvider, IEmailCodeProvider
{
    public static readonly EventId CodeSent = new(1, nameof(CodeSent));

    // The package makes the codes and checks them. This class only delivers.
    public bool ChecksCodes => false;

    public Task<bool> SendAsync(PhoneCodeMessage message, CancellationToken cancellationToken)
    {
        return Send(message.Purpose, message.Phone, message.Code);
    }

    public Task<bool> SendAsync(EmailCodeMessage message, CancellationToken cancellationToken)
    {
        return Send(message.Purpose, message.Email, message.Code);
    }

    private Task<bool> Send(string purpose, string to, string? code)
    {
        logger.LogInformation(CodeSent, "Code {Code} to {To}, for {Purpose}.", code, to, purpose);

        return Task.FromResult(true);
    }
}
