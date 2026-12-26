using Microsoft.AspNetCore.Http;
using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;

/// <summary>
/// What an endpoint answers: the HTTP status code, and the answer or a refusal as the body. An override that calls the base
/// reads it, and can change it, before the client gets it.
/// </summary>
public sealed class AuthEndpointResult<T>
{
    /// <summary>The HTTP status code: 200 unless the endpoint says otherwise.</summary>
    public int StatusCode { get; set; } = StatusCodes.Status200OK;

    /// <summary>The body of a success.</summary>
    public T? Answer { get; set; }

    /// <summary>The body of a refusal; when it is set, it is what the client gets.</summary>
    public RefusedAnswer? Refusal { get; set; }

    /// <summary>The address the browser is sent to, in the place of a body.</summary>
    public string? RedirectTo { get; set; }

    /// <summary>Sends the browser to <paramref name="address"/>: a 302 with no body.</summary>
    public static AuthEndpointResult<T> Redirect(string address)
    {
        return new()
        {
            StatusCode = StatusCodes.Status302Found,
            RedirectTo = address,
        };
    }

    /// <summary>A success with <paramref name="answer"/> as the body.</summary>
    public static AuthEndpointResult<T> Ok(T answer, int statusCode = StatusCodes.Status200OK)
    {
        return new()
        {
            StatusCode = statusCode,
            Answer = answer,
        };
    }

    /// <summary>
    /// A refusal: <paramref name="title"/> for a person in <c>Message.Title</c>, and <paramref name="code"/> for a program in
    /// <c>Code</c> and <c>Reason</c>.
    /// </summary>
    /// <remarks>
    /// The title is answered as given: say it in the request's language, with <c>ShiftAuthLocalizer</c> from the services
    /// (<c>localizer["Your text."]</c>) or a localizer of the host's.
    /// </remarks>
    public static AuthEndpointResult<T> Failed(int statusCode, AuthResultCode code, string title)
    {
        return Refused(AuthFailure.Exception(statusCode, code, title));
    }

    /// <summary>The refusal an exception carries.</summary>
    internal static AuthEndpointResult<T> Refused(ShiftEntityException exception)
    {
        return new()
        {
            StatusCode = exception.HttpStatusCode,
            Refusal = AuthFailure.AnswerOf(exception),
        };
    }

    // The runtime type is written, so the fields of a host's derived answer are in the body.
    internal IResult ToHttp()
    {
        if (Refusal is { } refusal)
            return Results.Json(refusal, statusCode: StatusCode);

        return RedirectTo is { } address
            ? Results.Redirect(address)
            : Results.Json<T>(Answer!, statusCode: StatusCode);
    }
}

/// <summary>Refusals that an endpoint, or a host's override, throws.</summary>
public static class AuthFailure
{
    /// <summary>The key of the code in the exception's <c>AdditionalData</c>.</summary>
    public const string CodeKey = "Code";

    /// <summary>
    /// A <see cref="ShiftEntityException"/> that answers <paramref name="statusCode"/>, <paramref name="title"/> in
    /// <c>Message.Title</c> and <paramref name="code"/> in <c>Code</c> and <c>Reason</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The title is answered as given: say it in the request's language, with <c>ShiftAuthLocalizer</c> from the services
    /// (<c>localizer["Your text."]</c>) or a localizer of the host's.
    /// </para>
    /// <para>
    /// A host's own <see cref="ShiftEntityException"/> is answered too: a text under <c>Code</c> in its additional data is
    /// the <c>Reason</c>, and the rest of that data is written into the answer.
    /// </para>
    /// </remarks>
    public static ShiftEntityException Exception(int statusCode, AuthResultCode code, string title)
    {
        return new(new Message(title), statusCode, Additional(code));
    }

    /// <summary>Whether a refusal is this one.</summary>
    internal static bool IsFor(ShiftEntityException exception, AuthResultCode code)
    {
        return exception.AdditionalData?.GetValueOrDefault(CodeKey) as string == code.ToString();
    }

    internal static Dictionary<string, object> Additional(AuthResultCode code)
    {
        return new()
        {
            [CodeKey] = code.ToString(),
        };
    }

    internal static RefusedAnswer AnswerOf(ShiftEntityException exception)
    {
        var additional = exception.AdditionalData ?? [];
        var reason = additional.GetValueOrDefault(CodeKey)?.ToString();

        AuthResultCode? known = Enum.TryParse<AuthResultCode>(reason, out var code) && Enum.IsDefined(code)
            ? code
            : null;

        return new()
        {
            Code = known is { } mine ? AuthFailureCodes.Of(mine) : CodeOf(exception.HttpStatusCode),
            PasswordFailure = known is { } rule ? AuthFailureCodes.PasswordFailureOf(rule) : null,
            Reason = reason,
            Message = exception.Message,
            Additional = additional
                .Where(x => x.Key != CodeKey)
                .ToDictionary(x => x.Key, x => (object?)x.Value),
        };
    }

    // A host's own refusal: what a client can do about it follows from its status code.
    private static AuthFailureCode CodeOf(int statusCode) => statusCode switch
    {
        StatusCodes.Status409Conflict => AuthFailureCode.StaleOperation,
        StatusCodes.Status503ServiceUnavailable => AuthFailureCode.Unavailable,
        _ => AuthFailureCode.InvalidRequest,
    };
}
