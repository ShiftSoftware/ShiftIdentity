using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using PhoneNumbers;
using ShiftSoftware.ShiftEntity.Core;
using ShiftSoftware.ShiftEntity.Model.HashIds;
using ShiftSoftware.ShiftIdentity.Core.Models;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Core.DTOs;
using ShiftSoftware.ShiftIdentity.Core.DTOs.User;
using ShiftSoftware.ShiftIdentity.Core.Enums;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using ShiftSoftware.ShiftIdentity.Data.IRepositories;
using ShiftSoftware.ShiftIdentity.Core.Localization;
using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ShiftSoftware.ShiftEntity.EFCore;
using ShiftSoftware.ShiftIdentity.AspNetCore.Authentication;
using ShiftSoftware.ShiftIdentity.Core.Authentication;

namespace ShiftSoftware.ShiftIdentity.AspNetCore.Services;

public partial class AuthService
{
    private readonly IUserRepository userRepo;

    private readonly ShiftIdentityConfiguration shiftIdentityConfigurations;

    private readonly TokenService tokenService;

    private readonly AuthCodeService authCodeService;

    private readonly ShiftIdentityLocalizer Loc;

    private readonly IHashIdService hashIdService;

    private readonly IServiceProvider? services;

    public AuthService(
        IUserRepository userRepo,
        ShiftIdentityConfiguration shiftIdentityConfiguration,
        TokenService tokenService,
        AuthCodeService authCodeService,
        ShiftIdentityLocalizer Loc,
        IHashIdService hashIdService,
        // Unused. Kept so that a host that constructs this service directly still compiles; remove it once no host does.
        TotpService totpService,
        IServiceProvider? services = null)
    {
        this.userRepo = userRepo;
        this.shiftIdentityConfigurations = shiftIdentityConfiguration;
        this.tokenService = tokenService;
        this.authCodeService = authCodeService;
        this.Loc = Loc;
        this.hashIdService = hashIdService;
        this.services = services;
    }

    public async Task<LoginResultModel> LoginAsync(LoginDTO loginDto)
    {
        // The direct issuer for hosts without the authority, such as an Azure Functions login. A host with the authority
        // signs in through api/identity/v2/login.
        if (services?.GetService<IdentityAdmissionServices>() is not null)
            return new LoginResultModel(LoginResultEnum.PasswordIncorrect, Loc["Username or password is incorrect"]);

        var username = loginDto.Username?.Trim();

        if (string.IsNullOrEmpty(username))
            return new LoginResultModel(LoginResultEnum.UsernameIncorrect, Loc["Username or password is incorrect"]);

        var user = await userRepo.GetUserByUsernameAsync(username);

        if (user is null)
        {
            // As long as a wrong password takes, so the time does not say that the username is unknown.
            AuthPasswordSignIn.CheckNoAccount(loginDto.Password);

            return new LoginResultModel(LoginResultEnum.UsernameIncorrect, Loc["Username or password is incorrect"]);
        }

        // Both credential formats verify: the legacy HMAC and the versioned adaptive hash the staged writers store.
        if (!AuthPasswordSignIn.CheckPassword(user, loginDto.Password))
        {
            //If password is incorrect update logigattempts
            user.LoginAttempts++;

            if (user.LoginAttempts >= shiftIdentityConfigurations.Security.LoginAttemptsForLockDown)
            {
                //If user exceeds login attemps for lockdown
                //Reset loginattemps and set lockdownuntil
                user.LoginAttempts = 0;
                user.LockDownUntil = DateTime.UtcNow.AddMinutes(shiftIdentityConfigurations.Security.LockDownInMinutes);
            }

            await SaveBookkeepingAsync("a wrong password");

            return new LoginResultModel(LoginResultEnum.PasswordIncorrect, Loc["Username or password is incorrect"]);
        }

        // The built-in username lookup already excludes deleted users; keep eligibility explicit here too.
        if (!user.IsActive || user.IsDeleted)
            return new LoginResultModel(LoginResultEnum.UserDeactive, Loc["The user is deactivated"]);

        //If user is lockdown
        var lockdownUntil = user.LockDownUntil ?? new DateTime(0);

        if (lockdownUntil > DateTime.UtcNow)
            return new LoginResultModel(
                LoginResultEnum.UserLockDown,
                Loc["User is lockdown for {0} minutes", shiftIdentityConfigurations.Security.LockDownInMinutes]);

        if (PasswordOnlyRefusal(user))
            return new LoginResultModel(
                LoginResultEnum.PasswordIncorrect,
                "This account requires an interactive sign-in. Contact your administrator.");

        //If user credentials are correct, then reset loginattempt and lockdownuntil
        user.LoginAttempts = 0;
        user.LockDownUntil = null;

        //Update lastseen
        if (user.UserLog is null)
            user.UserLog = new Data.Entities.UserLog { LastSeen = DateTimeOffset.UtcNow };
        else
            user.UserLog.LastSeen = DateTimeOffset.UtcNow;

        await SaveBookkeepingAsync("a sign-in");

        TokenDTO tokenDTO = tokenService.IssueLoginToken(user);

        return new LoginResultModel(tokenDTO);
    }

    // The sign-in bookkeeping is saved through the user repository. When a step that runs after the commit of that save
    // fails, such as an after-commit handler that a host registered on users, the bookkeeping is committed all the same:
    // the call goes on as saved, and each failure is logged. A wrong password then gets its usual answer, a sign-in its
    // token, and a refresh its token, rather than an error or an ended session.
    private async Task SaveBookkeepingAsync(string what)
    {
        try
        {
            await userRepo.SaveChangesAsync();
        }
        catch (AfterCommitException saved)
        {
            var logger = services?.GetService<ILogger<AuthService>>();

            foreach (var failure in saved.Failures)
            {
                logger?.LogError(
                    failure,
                    "The sign-in bookkeeping of {What} was saved, but a step that runs after the commit failed. " +
                    "The call goes on as saved.",
                    what);
            }
        }
    }

    /// <summary>
    /// The only issuance entry point for the dashboard's legacy flows (password change, enrollment confirmation).
    /// It applies the eligibility TokenService alone never checked: an inactive or deleted user gets no credential.
    /// Forced password change and the MFA policy still decide which token kind is issued.
    /// </summary>
    public TokenDTO? IssueLoginToken(User user, bool mfaSatisfiedThisSession = false)
    {
        // A bare user/Boolean is not a staged proof. Compatibility completions carry their SQL operation instead.
        if (services?.GetService<IdentityAdmissionServices>() is not null)
            return null;

        if (user is null || !user.IsActive || user.IsDeleted || PasswordOnlyRefusal(user))
            return null;

        return tokenService.IssueLoginToken(user, mfaSatisfiedThisSession);
    }

    public async Task<TokenDTO?> GenrerateExternalTokenWithAppIdOnly(GenerateExternalTokenWithAppIdOnlyDTO dto)
    {
        if (services?.GetService<IdentityAdmissionServices>() is { } admission)
        {
            return (await ExchangeAppCodeAsync(admission, DeployedExchangeRequest(dto), CancellationToken.None) as SessionIssued)
                ?.Session;
        }

        var authCode = await authCodeService.VerifyCodeByAppIdOnly(dto.AppId, dto.AuthCode, dto.CodeVerifier);

        if (authCode is null)
        {
            Console.WriteLine("VerifyCodeByAppIdOnly returnd null");

            return null;
        }

        var user = await userRepo.FindAsync(authCode.UserID, disableDefaultDataLevelAccess: true, disableGlobalFilters: true);

        if (user is null)
        {
            Console.WriteLine("userRepo returnd null");

            return null;
        }

        var token = tokenService.GenerateExternalJwtToken(user, authCode);

        return token;
    }

    private bool PasswordOnlyRefusal(User user) =>
        shiftIdentityConfigurations.Security.PasswordOnly &&
        (user.RequireChangePassword ||
            shiftIdentityConfigurations.MfaSettings.Mandatory ||
            (user.SecurityState is { } state
                ? state.ProtectedTotpSecret is not null ||
                    state.LocalMfaRecoveryRequired ||
                    (state.FactorGeneration <= 1 && user.TotpSecret is not null)
                : user.TotpSecret is not null));

    public async Task<TokenDTO?> RefreshAsync(string refreshToken)
    {
        if (services?.GetService<IdentityAdmissionServices>() is { } admission)
        {
            return (await RenewCompatibleSessionAsync(admission, new(refreshToken), CancellationToken.None) as SessionIssued)
                ?.Session;
        }

        try
        {
            var claimPrincipal = tokenService.GetPrincipalFromRefreshToken(refreshToken);

            if (claimPrincipal is null)
                return null;

            var userId = claimPrincipal?.FindFirstValue(ClaimTypes.NameIdentifier);

            if (userId is null)
                return null;

            // Accept both formats: hash-encoded (new) and raw numeric (pre-change) refresh tokens.
            var decodedUserId = hashIdService.Decode<UserDTO>(userId);

            if (decodedUserId <= 0 && long.TryParse(userId, out var rawUserId))
                decodedUserId = rawUserId;

            var user = await userRepo.FindAsync(decodedUserId, disableDefaultDataLevelAccess: true, disableGlobalFilters: true);

            if (user is null || !user.IsActive || user.IsDeleted || PasswordOnlyRefusal(user))
                return null;

            var token = tokenService.GenerateToken(user);

            //Update lastseen
            if (user.UserLog is null)
                user.UserLog = new Data.Entities.UserLog { LastSeen = DateTimeOffset.UtcNow };
            else
                user.UserLog.LastSeen = DateTimeOffset.UtcNow;

            await SaveBookkeepingAsync("a refresh");

            return token;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
