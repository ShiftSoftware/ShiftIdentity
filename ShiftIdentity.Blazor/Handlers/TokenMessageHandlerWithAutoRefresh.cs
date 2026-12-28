using ShiftSoftware.ShiftIdentity.Blazor.Services;
using System.Net.Http.Headers;

namespace ShiftSoftware.ShiftIdentity.Blazor.Handlers;

public class TokenMessageHandlerWithAutoRefresh : DelegatingHandler
{
    private readonly IdentitySession tokenStore;
    private readonly AdministratorActionContinuation? administratorActions;

    public TokenMessageHandlerWithAutoRefresh(IdentitySession tokenProvider, AdministratorActionContinuation? administratorActions = null)
    {
        //add this to solve "The inner handler has not been assigned"
        InnerHandler = new HttpClientHandler();

        tokenStore = tokenProvider;
        this.administratorActions = administratorActions;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var token = await tokenStore.BearerAsync();
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return administratorActions is null
            ? await base.SendAsync(await CloneRequestIfNeededAsync(request), cancellationToken)
            : await administratorActions.SendAsync(request, async (message, ct) => await base.SendAsync(await CloneRequestIfNeededAsync(message), ct), cancellationToken);
    }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var token = tokenStore.BearerAsync().GetAwaiter().GetResult();
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return base.Send(CloneRequestIfNeededAsync(request).GetAwaiter().GetResult(), cancellationToken);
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
