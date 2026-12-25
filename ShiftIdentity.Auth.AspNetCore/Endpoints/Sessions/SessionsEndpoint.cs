using Microsoft.Extensions.DependencyInjection;
using ShiftMapper;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Mapping;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.Sessions;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Sessions;

/// <summary><see cref="SessionsEndpoint{TAccount, TSession, TView}"/> with the package's own answer.</summary>
public class SessionsEndpoint<TAccount, TSession> : SessionsEndpoint<TAccount, TSession, SessionView>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new();

/// <summary>Answers the devices the signed-in account is signed in on, the most recently used first.</summary>
/// <remarks>The steps, in order: <see cref="CheckAsync"/>, the account, its sessions, <see cref="ToResponseAsync"/> for each.</remarks>
/// <typeparam name="TAccount">The host's account entity.</typeparam>
/// <typeparam name="TSession">The host's session entity.</typeparam>
/// <typeparam name="TView">One device in the answer: the package's, or the host's with its own fields.</typeparam>
[ShiftMapperDeclaresMap(nameof(TSession), nameof(TView), Rules = typeof(AuthConversions))]
public class SessionsEndpoint<TAccount, TSession, TView> : AuthEndpoint<AuthNoRequest, DevicesAnswer<TView>>
    where TAccount : class, IAuthAccount
    where TSession : AuthSession<TSession>, new()
    where TView : SessionView, new()
{
    internal override IEnumerable<(Type Source, Type Destination)> RequiredMaps
    {
        get
        {
            if (typeof(TView) != typeof(SessionView))
                yield return (typeof(TSession), typeof(TView));
        }
    }

    /// <inheritdoc/>
    public override async Task<AuthEndpointResult<DevicesAnswer<TView>>> HandleAsync(AuthNoRequest request, AuthEndpointContext context)
    {
        var host = context.Services.GetRequiredService<AuthEndpointHost<TAccount, TSession>>();

        await CheckAsync(context);

        var caller = await host.SignedInAsync(context);

        context.SignedIn = caller.Device;

        var sessions = await host.DevicesAsync(caller, context.CancellationToken);
        var views = new List<TView>(sessions.Count);

        foreach (var session in sessions)
            views.Add(await ToResponseAsync(session, context));

        return AuthEndpointResult<DevicesAnswer<TView>>.Ok(new() { Devices = views });
    }

    /// <summary>The host's own check, before the account is read. Throw <see cref="AuthFailure.Exception"/> to refuse.</summary>
    protected virtual Task CheckAsync(AuthEndpointContext context) => Task.CompletedTask;

    /// <summary>Makes one device's answer. The base maps the host's extra fields; an override adds to it.</summary>
    protected virtual Task<TView> ToResponseAsync(TSession session, AuthEndpointContext context)
    {
        // Asked for only when a host extended the view: without that there is nothing to map and the host may have no mapper.
        var view = typeof(TView) == typeof(SessionView)
            ? new TView()
            : context.Services.GetRequiredService<IMapper>().Map<TSession, TView>(session);

        context.Services.GetRequiredService<AuthEndpointHost<TAccount, TSession>>().Describe(session, view);

        view.ID = session.ID;
        view.Current = session.ID == (context.SignedIn is { } asking ? asking.SessionID : context.User.SessionID());
        view.DeviceID = session.DeviceID;
        view.SignedInAt = session.SignedInAt;
        view.LastSeenAt = session.LastSeenAt;

        return Task.FromResult(view);
    }
}
