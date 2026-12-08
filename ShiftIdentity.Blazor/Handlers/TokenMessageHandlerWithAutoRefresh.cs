using ShiftSoftware.ShiftIdentity.Blazor.Services;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;

namespace ShiftSoftware.ShiftIdentity.Blazor.Handlers;

public class TokenMessageHandlerWithAutoRefresh : DelegatingHandler
{
    private readonly IdentitySession tokenStore;
    private readonly MessageService msg;
    private readonly AdministratorActionContinuation? administratorActions;

    // On a dead-session 401 (the session could not be renewed, so an empty bearer went out) we remove the stored
    // token and show this banner. Removing it is essential, not optional: while a dead token lingers, the app
    // believes the user is signed in, every request 401s, and the login page sends them back to "/" as signed in,
    // so they can neither use the app nor sign in. Removal tells the app's authentication state, so an app that
    // guards its pages shows its sign-in page. The success branch clears the banner once a session returns (for
    // example after they sign in on another tab). A renewal that got no answer from the Identity host is different: the
    // session is still good, so the request fails before it is sent (see BearerOf) and nothing is removed.
    private const string SessionExpiredMessage = "Your session has expired. Please login again (in another tab). ";
    private const string SessionExpiredLinkText = "Login another tab";

    public TokenMessageHandlerWithAutoRefresh(IdentitySession tokenProvider, MessageService msg, AdministratorActionContinuation? administratorActions = null)
    {
        //add this to solve "The inner handler has not been assigned"
        InnerHandler = new HttpClientHandler();

        tokenStore = tokenProvider;
        this.msg = msg;
        this.administratorActions = administratorActions;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var token = BearerOf(await tokenStore.ReadAsync());
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var result = administratorActions is null
            ? await base.SendAsync(await CloneRequestIfNeededAsync(request), cancellationToken)
            : await administratorActions.SendAsync(request, async (message, ct) => await base.SendAsync(await CloneRequestIfNeededAsync(message), ct), cancellationToken);

        if(result.IsSuccessStatusCode)
            await this.msg.RemoveWarningMessageAsync();
        else if (result.StatusCode == HttpStatusCode.Unauthorized && string.IsNullOrWhiteSpace(token))
        {
            await tokenStore.RemoveTokenAsync();
            await this.msg.ShowWarningMessageAsync(SessionExpiredMessage, SessionExpiredLinkText);
        }

        return result;
    }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var token = BearerOf(tokenStore.ReadAsync().GetAwaiter().GetResult());
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var result = base.Send(CloneRequestIfNeededAsync(request).GetAwaiter().GetResult(), cancellationToken);

        if (result.IsSuccessStatusCode)
            this.msg.RemoveWarningMessageAsync().Wait();
        else if (result.StatusCode == HttpStatusCode.Unauthorized && string.IsNullOrWhiteSpace(token))
        {
            tokenStore.RemoveTokenAsync().Wait();
            this.msg.ShowWarningMessageAsync(SessionExpiredMessage, SessionExpiredLinkText).Wait();
        }

        return result;
    }

    // The session could not be renewed now (the Identity host gave no answer, or other apps saved a new session during
    // both renewals), and the access token has run out. The session stays, and a later request renews it. This request
    // fails the way a network failure does: without a token it would only get a 401, and that 401 would remove a
    // session that is still good.
    private static string BearerOf(IdentitySession.SessionRead read)
    {
        if (read.Token is null && read.Unavailable)
        {
            throw new HttpRequestException("The session could not be renewed now. The session is kept. Try again.");
        }

        return read.Token?.Token ?? "";
    }

    private async Task<HttpRequestMessage> CloneRequestIfNeededAsync(HttpRequestMessage request)
    {
        // Only clone if we have content that might be read-once
        if (request.Content == null)
            return request;

        // Create a new request with the same properties
        var clone = new HttpRequestMessage(request.Method, request.RequestUri)
        {
            Version = request.Version
        };

        // Copy headers
        foreach (var header in request.Headers)
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);

        // Clone content if present
        if (request.Content != null)
        {
            var contentBytes = await request.Content.ReadAsByteArrayAsync();
            clone.Content = new ByteArrayContent(contentBytes);

            // Copy content headers
            foreach (var header in request.Content.Headers)
                clone.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        // Copy properties
        foreach (var prop in request.Options)
            clone.Options.TryAdd(prop.Key, prop.Value);

        return clone;
    }
}
