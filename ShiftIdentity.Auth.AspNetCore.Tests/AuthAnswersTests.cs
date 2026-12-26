using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Localization;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using Xunit;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Tests;

/// <summary>
/// The status code of every refusal. They are a contract with the clients, and the ones ShiftIdentity's own sign-in
/// answers: 400 for a refusal, 403 when the person must sign in again first, 409 for an account that changed meanwhile, and
/// 503 for a request that may work later.
/// </summary>
public sealed class AuthAnswersTests
{
    private readonly AuthAnswers answers = new(new ShiftAuthLocalizer());

    [Fact]
    public void Every_refusal_answers_400_but_a_sign_in_again_a_conflict_and_what_may_work_later()
    {
        Dictionary<AuthResultCode, int> others = new()
        {
            [AuthResultCode.ReauthenticationRequired] = 403,
            [AuthResultCode.Conflict] = 409,
            [AuthResultCode.SessionOutdated] = 409,
            [AuthResultCode.StepOutdated] = 409,
            [AuthResultCode.DeviceCodeDecided] = 409,
            [AuthResultCode.SendFailed] = 503,
            [AuthResultCode.SessionHeld] = 503,
            [AuthResultCode.Unavailable] = 503,
        };

        Assert.All(
            Enum.GetValues<AuthResultCode>(),
            code => Assert.Equal((code, others.GetValueOrDefault(code, 400)), (code, answers.Refuse(code).HttpStatusCode)));
    }

    [Fact]
    public void A_field_or_a_wait_in_the_refusal_does_not_change_its_status()
    {
        Assert.Equal(400, answers.Refuse(AuthResultCode.IdentifierInUse, "Phone").HttpStatusCode);
        Assert.Equal(400, answers.RefuseSend(AuthResultCode.ResendTooSoon, DateTimeOffset.UtcNow).HttpStatusCode);
        Assert.Equal(503, answers.RefuseSend(AuthResultCode.SendFailed, null).HttpStatusCode);
    }
}
