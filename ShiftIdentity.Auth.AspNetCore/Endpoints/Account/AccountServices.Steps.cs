using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Authenticator;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;
using ShiftSoftware.ShiftIdentity.Auth.ExternalLogins;
using ShiftSoftware.ShiftIdentity.Auth.Identifiers;
using ShiftSoftware.ShiftIdentity.Auth.Operations;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

// The steps that register, the sign-ins and the password endpoints share: which step comes next, the phone or email a code
// proves, a new password, and saving a new account.
internal sealed partial class AccountServices<TAccount, TSession>
{
    /// <summary>Whether the account owes a new password, as an administrator may have asked.</summary>
    public static bool MustChangePassword(TAccount account)
    {
        return account is IPasswordAuthAccount { RequireChangePassword: true };
    }

    /// <summary>The account's phone and email, which its password may not be.</summary>
    public static IReadOnlyList<string> NamesOf(TAccount account)
    {
        string?[] names = [(account as IPhoneAuthAccount)?.Phone, (account as IEmailAuthAccount)?.Email];

        return [.. names.OfType<string>().Where(x => x.Length > 0)];
    }

    /// <summary>Whether a sign-in whose first proof was right owes nothing more. Only then is the count of wrong proofs cleared.</summary>
    /// <param name="account">The account.</param>
    /// <param name="state">Its security state.</param>
    /// <param name="provider">The provider that proved the person, or null.</param>
    public bool IsComplete(TAccount account, AuthSecurityState state, AuthProvider? provider = null)
    {
        return !OwesPassword(account, provider) && !OwesCode(state, provider);
    }

    /// <summary>
    /// The answer for a sign-in that owes a step more, or null when a session may start. A new password comes first, then the
    /// code of the authenticator.
    /// </summary>
    public SignInAnswer? NextStep(
        TAccount account,
        AuthSecurityState state,
        string codeChallenge,
        string? deviceID,
        AuthProvider? provider = null)
    {
        if (IsComplete(account, state, provider))
            return null;

        var owesPassword = OwesPassword(account, provider);

        var operation = new AuthOperation
        {
            Purpose = owesPassword ? AuthOperationPurpose.PasswordChange : AuthOperationPurpose.Login,
            Step = owesPassword ? AuthOperationStep.PasswordChange : AuthOperationStep.ExistingMfa,
            AccountID = account.ID,
            SecurityVersion = state.SecurityVersion,
            FactorGeneration = state.FactorGeneration,
            CodeChallenge = codeChallenge,
            ExpiresAt = Operations.Now + Options.Password.StepLifetime,
            DeviceID = deviceID,
            Provider = provider,
        };

        return new() { Challenge = ChallengeFor(operation) };
    }

    /// <summary>Whether the host sends codes to this kind of identifier.</summary>
    public bool Sends(AuthIdentifierKind kind)
    {
        return Codes?.Sends(kind) == true;
    }

    /// <summary>The one phone or email of a request for a code, or a refusal.</summary>
    public AuthDestination ReadDestination(PhoneOrEmailRequest request)
    {
        var hasPhone = !string.IsNullOrWhiteSpace(request.Phone);
        var hasEmail = !string.IsNullOrWhiteSpace(request.Email);

        if (hasPhone == hasEmail)
            throw Answers.Refuse(AuthResultCode.InvalidRequest);

        var to = hasPhone
            ? ReadPhone(request.Phone!, nameof(request.Phone))
            : ReadEmail(request.Email!, nameof(request.Email));

        if (!Sends(to.Kind))
            throw Answers.Refuse(AuthResultCode.IdentifierInvalid, to.Field);

        return to;
    }

    /// <summary>A phone as it is stored, or a refusal about the field.</summary>
    public AuthDestination ReadPhone(string value, string field)
    {
        // An account without the column would lose the value without a word.
        if (!typeof(IPhoneAuthAccount).IsAssignableFrom(typeof(TAccount)))
            throw Answers.Refuse(AuthResultCode.IdentifierInvalid, field);

        var phone = Keys.Normalize(AuthIdentifierKind.Phone, value)
            ?? throw Answers.Refuse(AuthResultCode.IdentifierInvalid, field);

        return new(AuthIdentifierKind.Phone, phone, field);
    }

    /// <summary>An email as it is stored, or a refusal about the field.</summary>
    public AuthDestination ReadEmail(string value, string field)
    {
        if (!typeof(IEmailAuthAccount).IsAssignableFrom(typeof(TAccount)))
            throw Answers.Refuse(AuthResultCode.IdentifierInvalid, field);

        if (Keys.Normalize(AuthIdentifierKind.Email, value) is null)
            throw Answers.Refuse(AuthResultCode.IdentifierInvalid, field);

        return new(AuthIdentifierKind.Email, value.Trim(), field);
    }

    /// <summary>
    /// The account that a proof of this phone or email signs in to; null when there is none. One that nobody proved counts
    /// only for an account with no proven one: otherwise anyone could type a stranger's number into their own account, or a
    /// stranger's account would be opened with a number that was never shown to be its own.
    /// </summary>
    public async Task<TAccount?> FindHolderAsync(AuthDestination identifier, CancellationToken cancellationToken)
    {
        var match = await Identifiers.FindAsync(identifier.Kind, identifier.Value, cancellationToken);

        if (match is null)
            return null;

        if (!match.Verified && await HasProvenAsync(match.AccountID, cancellationToken))
            return null;

        return await Store.FindAsync(match.AccountID, cancellationToken);
    }

    /// <summary>Checks a code that was sent for an account and uses it up, and answers that account.</summary>
    public async Task<TAccount> AcceptSentCodeAsync(AuthDestination from, string purpose, string code, CancellationToken cancellationToken)
    {
        if (await Codes!.CheckAsync(from, purpose, code, cancellationToken) is { } refusal)
            throw Answers.Refuse(refusal, nameof(CodeSignInRequest.Code));

        // Codes are delivered for accounts alone, so it was there a moment ago.
        return await FindHolderAsync(from, cancellationToken)
            ?? throw Answers.Refuse(AuthResultCode.Conflict);
    }

    /// <summary>
    /// Records, under the account's lock, that its person holds this phone or email. False when it is not the account's any
    /// more. The caller saves.
    /// </summary>
    /// <remarks>
    /// The first proof of an account makes it the person's: whoever registered it may have typed a number that is not theirs.
    /// What they set is removed (the password, the authenticator) and their devices are signed out.
    /// </remarks>
    public async Task<bool> ProveAsync(
        TAccount account,
        AuthSecurityState state,
        AuthDestination identifier,
        CancellationToken cancellationToken)
    {
        var match = await Identifiers.FindAsync(identifier.Kind, identifier.Value, cancellationToken);

        if (match is null || match.AccountID != account.ID)
            return false;

        if (match.Verified)
            return true;

        if (await HasProvenAsync(account.ID, cancellationToken))
            return false;

        if (!await Identifiers.VerifyAsync(account.ID, identifier.Kind, identifier.Value, cancellationToken))
            return false;

        if (account is IPasswordAuthAccount withPassword)
        {
            withPassword.PasswordHash = [];
            withPassword.Salt = [];
            withPassword.RequireChangePassword = false;
        }

        if (state.HasAuthenticator)
            AuthAuthenticator.Remove(state);

        state.SecurityVersion = checked(state.SecurityVersion + 1);

        return true;
    }

    /// <summary>Refuses a new password that breaks a rule, or that is one of the names. The rules only, which cost nothing.</summary>
    public void RequireGoodPassword(string password, IReadOnlyList<string> names, string field)
    {
        foreach (var name in names.DefaultIfEmpty(""))
        {
            if (Passwords.Policy.Validate(password, name) is { } failure)
                throw Answers.Refuse(AuthResultCodes.Of(failure), field);
        }
    }

    /// <summary>Hashes a new password, which is slow: called outside the lock, on the account and state as read.</summary>
    public AuthNewPassword PreparePassword(TAccount account, AuthSecurityState state, string password)
    {
        return Passwords.Prepare((IPasswordAuthAccount)account, state, NamesOf(account).FirstOrDefault() ?? "", password);
    }

    /// <summary>
    /// Saves a new account with its security state, its phone and email and what <paramref name="add"/> adds, in one
    /// transaction: all of them or none.
    /// </summary>
    /// <param name="account">The account, complete.</param>
    /// <param name="securityVersion">The version its password raised, or zero.</param>
    /// <param name="identifiers">Its phone and email.</param>
    /// <param name="add">Adds rows that need the account's ID.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<AuthSecurityState> AddAccountAsync(
        TAccount account,
        long securityVersion,
        IReadOnlyList<NewIdentifier> identifiers,
        Action? add,
        CancellationToken cancellationToken)
    {
        await using var transaction = await Db.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            // Saved first: the rows below need the account's ID.
            await Store.AddAsync(account, cancellationToken);

            foreach (var ((kind, value, field), verified) in identifiers)
            {
                var result = await Identifiers.SetAsync(account.ID, kind, value, verified, cancellationToken);

                if (AuthResultCodes.Of(result) is { } code)
                    throw Answers.Refuse(code, field);
            }

            add?.Invoke();

            var state = await Security.LockAsync(account.ID, cancellationToken);

            state.SecurityVersion = securityVersion;

            try
            {
                await Security.SaveAsync(state, cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Off SQL Server nothing locks the identifier, so the second of two registrations at once fails here.
                throw Answers.Refuse(AuthResultCode.Conflict);
            }

            await transaction.CommitAsync(cancellationToken);

            return state;
        }
        catch
        {
            // The transaction rolls back as it is disposed. The context still holds its rows as if they were saved.
            Db.ChangeTracker.Clear();

            throw;
        }
    }

    /// <summary>Whether the account gives a code of its authenticator. After a provider only when the host asks for it.</summary>
    public bool OwesCode(AuthSecurityState state, AuthProvider? provider = null)
    {
        return Mfa is not null
            && state.HasAuthenticator
            && (provider is null || Options.Providers.RequireMfa);
    }

    /// <summary>
    /// Whether the account sets a new password before it goes on. Never after a provider: its person may not know the
    /// password they would replace.
    /// </summary>
    public bool OwesPassword(TAccount account, AuthProvider? provider = null)
    {
        return provider is null && Options.Password.Enabled && MustChangePassword(account);
    }

    // A phone or an email it proved, a username the host gave it, or a provider's account.
    private async Task<bool> HasProvenAsync(long accountID, CancellationToken cancellationToken)
    {
        var identifiers = await Identifiers.ListAsync(accountID, cancellationToken);

        if (identifiers.Any(x => x.Verified))
            return true;

        return Options.Providers.Enabled
            && await Db.Set<AuthProviderLink>().AnyAsync(x => x.AccountID == accountID, cancellationToken);
    }
}

/// <summary>A phone or an email of an account that is being made, and whether it was proven.</summary>
internal sealed record NewIdentifier(AuthDestination Identifier, bool Verified);
