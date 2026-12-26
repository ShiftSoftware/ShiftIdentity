namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;

/// <summary>
/// One ready-made endpoint: it reads <typeparamref name="TRequest"/>, calls the ShiftIdentity.Auth services in the right
/// order, and answers <typeparamref name="TResponse"/>. A host changes one by deriving from it,
/// overriding <see cref="HandleAsync"/> (calling the base keeps every check), and naming the new class with
/// <c>Replace&lt;TEndpoint, TReplacement&gt;()</c> on the registration.
/// </summary>
/// <remarks>
/// The class is created for each request from the request's services, so its constructor can take anything registered,
/// the host's context included.
/// </remarks>
/// <typeparam name="TRequest">The request body; <see cref="AuthNoRequest"/> for an endpoint that reads none.</typeparam>
/// <typeparam name="TResponse">The body of its success: an <see cref="Contracts.AuthAnswer"/> on every ready-made endpoint.</typeparam>
public abstract class AuthEndpoint<TRequest, TResponse> : IAuthEndpoint
    where TRequest : class
{
    /// <summary>
    /// Handles one request. Answer with <see cref="AuthEndpointResult{T}"/>, or throw a
    /// <see cref="ShiftSoftware.ShiftEntity.Model.ShiftEntityException"/>, which reaches the client as a
    /// <see cref="Contracts.RefusedAnswer"/> with its status code.
    /// </summary>
    public abstract Task<AuthEndpointResult<TResponse>> HandleAsync(TRequest request, AuthEndpointContext context);

    /// <summary>
    /// The maps this endpoint needs from the host's ShiftMapper <c>IMapper</c>, as source and destination types. Mapping
    /// the endpoints stops at startup when one is missing, instead of failing on the first request.
    /// </summary>
    internal virtual IEnumerable<(Type Source, Type Destination)> RequiredMaps => [];

    IEnumerable<(Type Source, Type Destination)> IAuthEndpoint.RequiredMaps => RequiredMaps;
}

/// <summary>What the mapping reads off any endpoint, whatever its request and response types.</summary>
internal interface IAuthEndpoint
{
    IEnumerable<(Type Source, Type Destination)> RequiredMaps { get; }
}

/// <summary>The request of an endpoint that reads no body, such as a <c>GET</c>.</summary>
public sealed class AuthNoRequest
{
    private AuthNoRequest()
    {
    }

    /// <summary>The one value.</summary>
    public static AuthNoRequest Instance { get; } = new();
}

/// <summary>The answer of an endpoint that writes no body, as it sends the browser to another address.</summary>
public sealed class AuthNoAnswer
{
    private AuthNoAnswer()
    {
    }
}
