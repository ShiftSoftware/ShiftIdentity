using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;

/// <summary>
/// What an endpoint answers: the HTTP status code and the <see cref="ShiftEntityResponse{T}"/> body. An override that
/// calls the base reads it, and can change it, before the client gets it.
/// </summary>
public sealed class AuthEndpointResult<T>
{
    /// <summary>The HTTP status code: 200 unless the endpoint says otherwise.</summary>
    public int StatusCode { get; set; } = 200;

    /// <summary>The body the client receives.</summary>
    public ShiftEntityResponse<T> Body { get; set; } = new();

    /// <summary>A success with <paramref name="entity"/> as the answer.</summary>
    public static AuthEndpointResult<T> Ok(T entity, int statusCode = 200)
    {
        return new()
        {
            StatusCode = statusCode,
            Body = new(entity),
        };
    }

    /// <summary>The refusal an exception carries.</summary>
    internal static AuthEndpointResult<T> Refused(ShiftEntityException exception)
    {
        return new()
        {
            StatusCode = exception.HttpStatusCode,
            Body = new()
            {
                Message = exception.Message,
                Additional = exception.AdditionalData,
            },
        };
    }

    /// <summary>
    /// A refusal: <paramref name="title"/> for a person in <c>Message.Title</c>, and <paramref name="code"/> for a program in
    /// <c>Additional["Code"]</c>.
    /// </summary>
    /// <remarks>
    /// The title is answered as given: say it in the request's language, with <c>ShiftAuthLocalizer</c> from the services
    /// (<c>localizer["Your text."]</c>) or a localizer of the host's.
    /// </remarks>
    public static AuthEndpointResult<T> Failed(int statusCode, AuthResultCode code, string title)
    {
        return new()
        {
            StatusCode = statusCode,
            Body = new()
            {
                Message = new(title),
                Additional = AuthFailure.Additional(code),
            },
        };
    }
}

/// <summary>Refusals that an endpoint, or a host's override, throws.</summary>
public static class AuthFailure
{
    /// <summary>The key of the code in <c>Additional</c>.</summary>
    public const string CodeKey = "Code";

    /// <summary>
    /// A <see cref="ShiftEntityException"/> that answers <paramref name="statusCode"/>, <paramref name="title"/> in
    /// <c>Message.Title</c> and <paramref name="code"/> in <c>Additional["Code"]</c>.
    /// </summary>
    /// <remarks>
    /// The title is answered as given: say it in the request's language, with <c>ShiftAuthLocalizer</c> from the services
    /// (<c>localizer["Your text."]</c>) or a localizer of the host's.
    /// </remarks>
    public static ShiftEntityException Exception(int statusCode, AuthResultCode code, string title)
    {
        return new(new Message(title), statusCode, Additional(code));
    }

    internal static Dictionary<string, object> Additional(AuthResultCode code)
    {
        return new()
        {
            [CodeKey] = code.ToString(),
        };
    }
}
