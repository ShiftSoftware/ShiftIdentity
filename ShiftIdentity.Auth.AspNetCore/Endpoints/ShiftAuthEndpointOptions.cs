using Microsoft.AspNetCore.Builder;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints;

/// <summary>Where the endpoints are mapped and which of them: set in <c>MapShiftAuthEndpoints</c>.</summary>
public sealed class ShiftAuthEndpointOptions
{
    /// <summary>The default route prefix.</summary>
    public const string DefaultPrefix = "api/auth";

    /// <summary>The route prefix of every endpoint; <see cref="DefaultPrefix"/> unless set.</summary>
    public string Prefix { get; set; } = DefaultPrefix;

    /// <summary>Each endpoint's route under the prefix; an endpoint with none set keeps its default route.</summary>
    public AuthRoutes Routes { get; } = new();

    /// <summary>Which groups are mapped; every group is, unless turned off. A group that is off answers 404.</summary>
    public AuthSwitches Groups { get; } = new();

    /// <summary>
    /// Which endpoints of those groups are mapped; every one is, unless turned off. One that is off answers 404:
    /// <c>Endpoints[AuthEndpoints.Register] = false</c> closes registration, for a host that makes the accounts itself.
    /// </summary>
    /// <remarks>
    /// A sign-in can answer a next step: keep <see cref="AuthEndpoints.SignInMfa"/> while accounts have an authenticator, and
    /// <see cref="AuthEndpoints.SignInNewPassword"/> while a password can be set to be changed.
    /// </remarks>
    public AuthSwitches Endpoints { get; } = new();

    /// <summary>How the answers are written; in ShiftEntity's response unless set.</summary>
    public IAuthAnswerFormat AnswerFormat { get; set; } = new ShiftEntityAnswerFormat();

    internal Dictionary<string, List<Action<RouteHandlerBuilder>>> Conventions { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Changes one endpoint the way any minimal API endpoint is changed: a rate limit, a policy, an endpoint filter,
    /// OpenAPI metadata. A rule for every endpoint goes on the group that <c>MapShiftAuthEndpoints</c> returns.
    /// </summary>
    /// <param name="endpoint">The endpoint's name.</param>
    /// <param name="configure">What to change.</param>
    public ShiftAuthEndpointOptions Configure(string endpoint, Action<RouteHandlerBuilder> configure)
    {
        ArgumentException.ThrowIfNullOrEmpty(endpoint);
        ArgumentNullException.ThrowIfNull(configure);

        if (!Conventions.TryGetValue(endpoint, out var list))
        {
            list = [];
            Conventions[endpoint] = list;
        }

        list.Add(configure);

        return this;
    }
}

/// <summary>The endpoints' routes under the prefix, by endpoint name.</summary>
public sealed class AuthRoutes
{
    internal Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The route the host set for <paramref name="endpoint"/>, or null for its default route.</summary>
    public string? this[string endpoint]
    {
        get => Values.GetValueOrDefault(endpoint);

        set
        {
            ArgumentException.ThrowIfNullOrEmpty(endpoint);

            if (value is null)
                Values.Remove(endpoint);
            else
                Values[endpoint] = value;
        }
    }
}

/// <summary>What is mapped, by name: the groups, or the endpoints.</summary>
public sealed class AuthSwitches
{
    internal Dictionary<string, bool> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="name"/> is mapped; true unless the host turned it off.</summary>
    public bool this[string name]
    {
        get => Values.GetValueOrDefault(name, true);

        set
        {
            ArgumentException.ThrowIfNullOrEmpty(name);

            Values[name] = value;
        }
    }
}
