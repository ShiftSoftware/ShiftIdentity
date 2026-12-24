using Microsoft.AspNetCore.Http;
using ShiftSoftware.ShiftEntity.Model;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;

/// <summary>
/// How the endpoints write their answers. A host whose clients read another body sets its own on
/// <see cref="ShiftAuthEndpointOptions.AnswerFormat"/>: the endpoints and their status codes stay the same.
/// </summary>
public interface IAuthAnswerFormat
{
    /// <summary>Writes a success or a refusal: a refusal has a <c>Message</c> and no <c>Entity</c>.</summary>
    /// <typeparam name="T">The endpoint's response; <see cref="object"/> for a refusal before the endpoint runs.</typeparam>
    IResult Write<T>(AuthEndpointResult<T> result);

    /// <summary>The type of the body for an endpoint's response, for the OpenAPI document; null to describe none.</summary>
    Type? BodyOf(Type response);
}

/// <summary>The endpoints' own format: <see cref="ShiftEntityResponse{T}"/>, as every ShiftEntity API answers.</summary>
public sealed class ShiftEntityAnswerFormat : IAuthAnswerFormat
{
    /// <inheritdoc/>
    public IResult Write<T>(AuthEndpointResult<T> result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return Results.Json(result.Body, statusCode: result.StatusCode);
    }

    /// <inheritdoc/>
    public Type? BodyOf(Type response) => typeof(ShiftEntityResponse<>).MakeGenericType(response);
}
