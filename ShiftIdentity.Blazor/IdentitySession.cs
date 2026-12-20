using ShiftSoftware.ShiftIdentity.Blazor.Services;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Core.Enums;

namespace ShiftSoftware.ShiftIdentity.Blazor;

/// <summary>Owns token renewal for the host. Customize persistence through <see cref="IIdentityTokenStorage"/>.</summary>
public sealed class IdentitySession
{
    private readonly IIdentityTokenStorage storage;
    private readonly IdentityRenewalTransport transport;
    private readonly LoginJsSession? loginJs;
    private readonly SemaphoreSlim state = new(1, 1);
    private long generation;
    private Renewal? renewal;
    // Whether this tab last knew of a saved session, from its own reads and writes. Another tab can sign out without
    // this one hearing of it, and the app goes on showing the session it was told about; the first read that finds the
    // session gone tells the app.
    private bool known;
    internal event Action? Changed;

    internal IdentitySession(IIdentityTokenStorage storage, IdentityRenewalTransport transport, LoginJsSession? loginJs = null)
    {
        this.storage = storage;
        this.transport = transport;
        this.loginJs = loginJs;
        if (loginJs is not null) loginJs.Changed += Notify;
    }

    /// <summary>Reads the current access token synchronously for authentication state. Use GetTokenAsync for requests.</summary>
    public string? GetToken() => transport.Readable(storage.Read())?.Token;

    /// <summary>Returns the stored token, renewing ordinary sessions when missing or within ten seconds of expiry.</summary>
    public async Task<TokenDTO?> GetTokenAsync()
    {
        return (await ReadAsync()).Token;
    }

    // Like GetTokenAsync, and it also says when the Identity host gave no answer to the renewal. The session stays then,
    // even when its access token has run out, and the app is not told that the user signed out: a later read renews it.
    internal async Task<SessionRead> ReadAsync()
    {
        var read = loginJs is null ? await ReadOrRenewAsync(false) : await ReadThroughLoginJsAsync(false);

        if (read.Token is not null)
        {
            known = true;
        }
        else if (known && !read.Unavailable)
        {
            known = false;
            Notify();
        }

        return read;
    }

    public async Task StoreTokenAsync(TokenDTO token)
    {
        transport.ValidateForStorage(token);
        await state.WaitAsync();
        try
        {
            generation++;
            await storage.WriteAsync(token);
            known = true;
        }
        finally { state.Release(); }
        Notify();
    }

    internal sealed record Checkpoint(long Generation, string? Access, string? Refresh);

    internal async Task<Checkpoint> ReadCheckpointAsync()
    {
        await state.WaitAsync();
        try
        {
            var token = await storage.ReadAsync();
            return new(generation, token?.Token, token?.RefreshToken);
        }
        finally { state.Release(); }
    }

    internal async Task<bool> MatchesAsync(Checkpoint expected) => expected == await ReadCheckpointAsync();

    internal async Task<bool> TryStoreTokenAsync(Checkpoint expected, TokenDTO replacement)
    {
        transport.ValidateForStorage(replacement);
        await state.WaitAsync();
        try
        {
            var current = await storage.ReadAsync();
            if (expected.Generation != generation || expected.Access != current?.Token || expected.Refresh != current?.RefreshToken) return false;
            generation++;
            await storage.WriteAsync(replacement);
            known = true;
        }
        finally { state.Release(); }
        Notify();
        return true;
    }

    /// <summary>
    /// Logs out: removes the saved session, then asks the Identity host to end this device, so its refresh token stops
    /// working at once. The host is asked best effort and for a few seconds at most; the browser is signed out either way.
    /// A host that keeps no device list (refresh tokens are not rotated) has nothing to end, and the token expires as before.
    /// </summary>
    public async Task LogOutAsync()
    {
        if (loginJs is not null)
        {
            await state.WaitAsync();
            try { generation++; known = false; }
            finally { state.Release(); }
            await loginJs.SignOutAsync();
            Notify();
            return;
        }

        string? refreshToken;
        await state.WaitAsync();
        try
        {
            var token = await storage.ReadAsync();
            // A restricted journey's temporary credential is no session of a device.
            refreshToken = token is { Flow: AuthPurpose.None } ? token.RefreshToken : null;
            generation++;
            await storage.RemoveAsync();
            known = false;
        }
        finally { state.Release(); }
        Notify();

        if (!string.IsNullOrWhiteSpace(refreshToken))
            await transport.LogOutAsync(refreshToken);
    }

    public async Task RemoveTokenAsync()
    {
        await state.WaitAsync();
        try
        {
            generation++;
            await storage.RemoveAsync();
            known = false;
        }
        finally { state.Release(); }
        Notify();
    }

    /// <summary>Renews through the same single-flight and storage-generation checks as refresh on read.</summary>
    internal async Task<bool> RenewAsync() => loginJs is null
        ? (await ReadOrRenewAsync(true)).Renewed
        : (await ReadThroughLoginJsAsync(true)).Renewed;

    // Login JS renews the session, one tab at a time, and saves it where storage reads it.
    private async Task<SessionRead> ReadThroughLoginJsAsync(bool renew)
    {
        var before = await storage.ReadAsync();
        if (before is null) return new(null, false);
        // Restricted legacy journeys cannot renew and must keep their temporary credential.
        if (before.Flow != AuthPurpose.None) return new(before, false);

        var read = await loginJs!.GetTokenAsync(renew);
        if (read == LoginJsSession.TokenRead.Unavailable) return new(null, false, Unavailable: true);
        if (read == LoginJsSession.TokenRead.SignInRequired) return new(null, false);

        var token = await storage.ReadAsync();
        return string.IsNullOrWhiteSpace(token?.Token) ? new(null, false) : new(token, renew);
    }

    private async Task<SessionRead> ReadOrRenewAsync(bool force)
    {
        var read = await ReadOrRenewOnceAsync(force);

        // Another app or tab saved a new session while this renewal ran, and this read cannot use it: its access token has
        // run out. Apps that share the refresh cookie do this. Renew once more from the session that is saved now.
        if (read.Replaced)
        {
            read = await ReadOrRenewOnceAsync(force);
        }

        // Replaced again. The session stays, as when the renewal gets no answer, and a later read renews it. Telling the
        // app that the user signed out would send a request with no token, and its 401 would remove the saved session.
        if (read.Replaced)
        {
            read = new(null, false, Unavailable: true);
        }

        return read;
    }

    private async Task<SessionRead> ReadOrRenewOnceAsync(bool force)
    {
        Renewal pending;
        var start = false;
        await state.WaitAsync();
        try
        {
            var before = await storage.ReadAsync();
            if (before is null) return new(null, false);
            // Restricted legacy journeys cannot renew and must keep their temporary credential.
            if (before.Flow != AuthPurpose.None || string.IsNullOrWhiteSpace(before.RefreshToken))
                return new(before, false);
            if (!force && !string.IsNullOrWhiteSpace(before.Token) && !JwtUtils.IsExpired(before.Token, 10) &&
                transport.Readable(before) is not null)
                return new(before, false);

            if (renewal is { } current && current.Matches(generation, before)) pending = current;
            else
            {
                // Publish the task before starting HTTP, including when the transport completes synchronously.
                pending = new(generation, before.Token, before.RefreshToken);
                renewal = pending;
                start = true;
            }
        }
        finally { state.Release(); }

        if (start) _ = CompleteRenewalAsync(pending);
        return await pending.Completion.Task;
    }

    private async Task CompleteRenewalAsync(Renewal pending)
    {
        try
        {
            var result = await transport.RenewAsync(pending.RefreshToken);
            SessionRead read;
            var changed = false;
            await state.WaitAsync();
            try
            {
                var current = await storage.ReadAsync();
                // Snapshot both strings: another tab can change storage without using this session.
                // Keep the gate through persistence so logout or a new login also wins during a slow write.
                if (!pending.Matches(generation, current))
                {
                    var readable = transport.Readable(current);

                    // A saved session that this read cannot use, but that has a refresh token, is renewed once more by
                    // ReadOrRenewAsync. Without a refresh token there is nothing to renew: the session has ended.
                    var replaced = readable is null && !string.IsNullOrWhiteSpace(current?.RefreshToken);

                    read = new(readable, readable is not null, Replaced: replaced);
                }
                else if (result.Token is { } token)
                {
                    generation++;
                    await storage.WriteAsync(token);
                    changed = true;
                    known = true;
                    read = new(token, true);
                }
                else if (result.Remove)
                {
                    generation++;
                    await storage.RemoveAsync();
                    changed = true;
                    known = false;
                    read = new(null, false);
                }
                else
                {
                    // The session stays, and its access token is used while it lasts. When the Identity host gave no answer,
                    // the read says so: the app is not told that the user signed out, and a later read renews the session.
                    read = new(result.KeepCurrentAccess ? transport.Readable(current) : null, false, Unavailable: result.Unanswered);
                }

                if (ReferenceEquals(renewal, pending)) renewal = null;
            }
            finally { state.Release(); }
            if (changed) Notify();
            pending.Completion.TrySetResult(read);
        }
        catch (Exception error)
        {
            await state.WaitAsync();
            try { if (ReferenceEquals(renewal, pending)) renewal = null; }
            finally { state.Release(); }
            pending.Completion.TrySetException(error);
        }
    }

    /// <summary>
    /// Tells the app that another tab or window changed the stored session: it renewed it, signed in or signed out.
    /// This tab's own writes tell the app already.
    /// </summary>
    internal void NotifyChangedElsewhere()
    {
        Notify();
    }

    private void Notify()
    {
        Changed?.Invoke();
    }

    // Unavailable: the session could not be renewed now, and it stays. Either the Identity host gave no answer, or
    // other apps saved a new session during both renewals. Replaced: another app or tab saved a new session during the
    // renewal; only ReadOrRenewAsync sees it, and it renews once more.
    internal sealed record SessionRead(TokenDTO? Token, bool Renewed, bool Unavailable = false, bool Replaced = false);
    private sealed record Renewal(long Generation, string? AccessToken, string RefreshToken)
    {
        public TaskCompletionSource<SessionRead> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Matches(long generation, TokenDTO? token) => Generation == generation &&
            token is not null && token.Token == AccessToken && token.RefreshToken == RefreshToken;
    }
}
