using ShiftSoftware.ShiftIdentity.Data.Mappers;
using Microsoft.EntityFrameworkCore;
using ShiftSoftware.ShiftEntity.Core;
using ShiftSoftware.ShiftEntity.EFCore;
using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftEntity.Model.Dtos;
using ShiftSoftware.ShiftIdentity.Auth.Passwords;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Core.Authentication;
using ShiftSoftware.ShiftIdentity.Core.DTOs.User;
using ShiftSoftware.ShiftIdentity.Core.DTOs.UserManager;
using ShiftSoftware.ShiftIdentity.Data.Authentication;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using ShiftSoftware.ShiftIdentity.Data.IRepositories;
using ShiftSoftware.ShiftIdentity.Core.Localization;
using ShiftSoftware.ShiftIdentity.Data.Services;
using System.Data;
using System.Net;

namespace ShiftSoftware.ShiftIdentity.Data.Repositories;

// THIN(ish) repository (Rung C): User's base CRUD is attribute-driven (the [ShiftEntitySecureEndpoint] on the User
// entity routes here). The repo SURVIVES because it's IUserRepository and holds the public methods the custom
// endpoints (UserEndpoints) + auth/account flows call. The heavy upsert moved to the User entity's
// IUpsertsShiftRepository hook; the mapping customizations are in the mapper class (Mappers/ShiftIdentityMapper.cs),
// and the base-ctor builder below holds only the Includes. No UpsertAsync/DeleteAsync overrides — feature-lock + protected
// guard are central (Phase 0).
//
// With the staged authority registered (IUserAccountAuthority), every sensitive change collected by the hooks and
// the bulk methods is admitted inside this repository's save transaction, just before the flush. One transaction
// then commits the ordinary edits, the security changes, the version increments and the audit rows together.
public class UserRepository :
    ShiftRepository<ShiftIdentityDbContext, User, UserListDTO, UserDTO>,
    IUserRepository
{
    private readonly ShiftIdentityLocalizer Loc;
    private readonly ShiftIdentityConfiguration configuration;
    private readonly IUserAccountAuthority? authority;

    // Security changes waiting for admission in the next save, and rows created by that save whose security state
    // must be recorded once their IDs exist. Both are cleared whether the save commits or fails.
    private readonly List<UserAccountChange> pendingChanges = [];
    private readonly List<UserAccountCreation> pendingCreations = [];

    // What the User upsert hook asked to send, for this repository's next save and no other. Cleared when that save
    // starts, whatever then happens to it.
    private readonly List<(User User, Func<Task> Send)> pendingSends = [];

    public UserRepository(ShiftIdentityDbContext db,
        ShiftIdentityDefaultDataLevelAccessOptions shiftIdentityDefaultDataLevelAccessOptions,
        ShiftIdentityLocalizer Loc,
        ShiftIdentityConfiguration configuration,
        IUserAccountAuthority? authority = null) : base(db, r =>
    {
        r.IncludeRelatedEntitiesWithFindAsync(
            x => x.Include(y => y.AccessTrees).ThenInclude(y => y.AccessTree),
            x => x.Include(y => y.UserLog),
            x => x.Include(y => y.SecurityState),
            x => x.Include(y => y.TeamUsers),
            x => x.Include(y => y.CompanyBranch),
            x => x.Include(y => y.Company)
        );
    })
    {
        this.Loc = Loc;
        this.configuration = configuration;
        this.authority = authority;
        this.ShiftRepositoryOptions.DefaultDataLevelAccessOptions = shiftIdentityDefaultDataLevelAccessOptions;
    }

    /// <summary>True when this host registered the staged authority; sensitive changes are then admitted, never written directly.</summary>
    public bool UsesAuthority => authority is not null;

    /// <summary>Requests one admitted verification grant, outside the repository transaction. The bulk route keeps each recipient's result.</summary>
    public Task<UserAccountDelivery> RequestVerificationAsync(long userID, CancellationToken cancellationToken) =>
        (authority ?? throw new InvalidOperationException("The identity authority is required."))
            .RequestVerificationAsync(userID, cancellationToken);

    /// <summary>Queues a sensitive change for admission by the staged authority in the next save.</summary>
    public void RequireAdmission(UserAccountChange change)
    {
        if (authority is null)
            throw new InvalidOperationException("The staged authority is not registered in this host.");

        pendingChanges.Add(change);
    }

    /// <summary>Queues a created user whose security state the staged authority records in the next save.</summary>
    public void RequireCreation(UserAccountCreation creation)
    {
        if (authority is null)
            throw new InvalidOperationException("The staged authority is not registered in this host.");

        pendingCreations.Add(creation);
    }

    /// <summary>
    /// Asks for a send to a user (the verification link the User form asked for) once this repository's next save,
    /// which writes that user, is committed. Asked again for the same user, the later send counts. The send goes
    /// with that save and with no other: <see cref="UserVerificationSend"/> takes it into the save, and a save that
    /// does not commit it, or that is switched off for it, drops it.
    /// </summary>
    internal void SendWhenCommitted(User user, Func<Task> send)
    {
        pendingSends.RemoveAll(pending => ReferenceEquals(pending.User, user));
        pendingSends.Add((user, send));
    }

    /// <summary>
    /// After the commit: requests the verification link through the staged delivery path and reports the outcome to
    /// the caller through the response envelope, so the form learns whether the host accepted the message.
    /// </summary>
    public async Task ReportVerificationAsync(IUserAccountAuthority authority, long userID)
    {
        var outcome = await authority.RequestVerificationAsync(userID, CancellationToken.None);
        AdditionalResponseData ??= new Dictionary<string, object>();
        AdditionalResponseData["EmailVerification"] = outcome.ToString();
    }

    /// <summary>
    /// The user's access trees: their user-specific access (<see cref="User.AccessTree"/>) and every assigned access
    /// tree, as sign-in puts them in the token (<see cref="UserCover.HeldTrees"/>). TypeAuth decides with them as one
    /// context; they aren't merged into one tree, which can't hold everything several grant together.
    /// </summary>
    public async Task<List<string>> GetEffectiveAccessTreesAsync(long userId)
    {
        var user = await db.Users
            .Include(x => x.AccessTrees).ThenInclude(x => x.AccessTree)
            .FirstOrDefaultAsync(x => x.ID == userId && !x.IsDeleted);

        if (user is null)
            throw new ShiftEntityException(new Message(Loc["Error"], Loc["User not found"]), (int)HttpStatusCode.NotFound);

        return UserCover.HeldTrees(user).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
    }

    public async Task<User?> GetUserByUsernameAsync(string username)
    {
        return await db.Users.Include(x => x.SecurityState).Include(x => x.UserLog).Include(x => x.AccessTrees).ThenInclude(x => x.AccessTree)
            .Include(x => x.CompanyBranch).Include(x => x.Company)
            .FirstOrDefaultAsync(x => x.Username == username && !x.IsDeleted);
    }

    public async Task<User?> GetUserByEmailAsync(string email)
    {
        return await db.Users.FirstOrDefaultAsync(x => x.Email == email && !x.IsDeleted);
    }

    public async Task<User?> ChangePasswordAsync(ChangePasswordDTO dto, long userId)
    {
        var user = await FindAsync(userId, null, disableDefaultDataLevelAccess: true, disableGlobalFilters: true);
        if (user is null)
            return null;

        // Both credential formats verify: the legacy HMAC and the versioned adaptive hash the staged writers store.
        if (!AuthPasswordHash.Verify(dto.CurrentPassword, user.Salt, user.PasswordHash))
            throw new ShiftEntityException(new Message(Loc["Validation Error"], Loc["Current Password is incorrect"]));

        if (dto.CurrentPassword == dto.NewPassword)
            throw new ShiftEntityException(new Message(Loc["Validation Error"], Loc["New Password can not be the same as the current password"]));


        var hash = HashService.GenerateHash(dto.NewPassword);
        user.PasswordHash = hash.PasswordHash;
        user.Salt = hash.Salt;

        //Set enforce password change flag to false
        user.RequireChangePassword = false;

        return user;
    }

    public async Task<User?> SetTotpSecret(byte[]? secret, long userId)
    {
        var user = await FindAsync(userId, null, disableGlobalFilters: true, disableDefaultDataLevelAccess: true);
        if (user is null)
            return null;

        await SetTotpSecret(secret, user);

        return user;
    }

    public Task<User?> SetTotpSecret(byte[]? secret, User user)
    {
        if (authority is null)
        {
            user.TotpSecret = secret;
            return Task.FromResult<User?>(user);
        }

        // The staged authority owns the factor. It is set up and replaced by the staged enrollment flows, after the
        // proofs they require, and removed by Turn off MFA or replaced through Recover authenticator, each with its
        // own permission and identity-check note. No repository write changes it.
        throw new InvalidOperationException("A host with the staged authority changes authenticators only through the admission flows.");
    }

    public async Task<User?> UpdateUserDataAsync(UserDataDTO dto, long userId)
    {
        var user = await FindAsync(userId, null, disableGlobalFilters: true, disableDefaultDataLevelAccess: true);

        if (user is null)
            return null;

        //Check if the user is built-in
        if (user.IsProtected)
            throw new ShiftEntityException(new Message(Loc["Error"], Loc["Built-In Data can't be modified."]), (int)HttpStatusCode.Forbidden);

        // The mapper checks legacy identity/contact fields before applying any ordinary edit.
        // This route cannot assign a new recovery contact or change verification state.
        dto.ApplyProfileEdits(user, Loc);

        return user;
    }

    // What the upsert hook asked to send for a user (the verification link for a new address) is not this method's to
    // run: it waits for the commit of the save that writes the user, wherever that commit is. This save hands each send
    // to its user for as long as the save runs, and UserVerificationSend takes it from there into the save. When the
    // save ends, whichever way, the users no longer carry it, so no later save can send it.
    public override async Task<int> SaveChangesAsync()
    {
        var sends = pendingSends.ToArray();
        pendingSends.Clear();

        foreach (var (user, send) in sends)
            user.verificationSendOfThisSave = send;

        try
        {
            return authority is null || (pendingChanges.Count == 0 && pendingCreations.Count == 0)
                ? await base.SaveChangesAsync()
                : await SaveAdmittedAsync(authority);
        }
        finally
        {
            foreach (var (user, _) in sends)
                user.verificationSendOfThisSave = null;

            pendingChanges.Clear();
            pendingCreations.Clear();
        }
    }

    // One transaction: admission (locks, current-state checks, version increments, audit rows) → the ordinary flush →
    // the security state of created rows → commit. A refusal or a failure at any stage leaves nothing committed.
    private async Task<int> SaveAdmittedAsync(IUserAccountAuthority authority)
    {
        var changes = pendingChanges.ToArray();
        var creations = pendingCreations.ToArray();
        pendingChanges.Clear();
        pendingCreations.Clear();

        // A caller that already opened a transaction keeps it; otherwise this save owns one.
        var owned = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted)
            : null;

        try
        {
            if (changes.Length > 0)
                await authority.AdmitAsync(db, changes, CancellationToken.None);

            var result = await base.SaveChangesAsync();

            if (creations.Length > 0)
                await authority.RegisterCreatedAsync(db, creations, CancellationToken.None);

            if (owned is not null)
                await owned.CommitAsync();

            return result;
        }
        catch (DbUpdateConcurrencyException)
        {
            // A row this save relied on changed after it was loaded; the locks make this rare, and nothing was kept.
            throw new ShiftEntityException(new Message(Loc["Conflict"], Loc["This user changed meanwhile. Reload the user and try again."]), (int)HttpStatusCode.Conflict);
        }
        catch (IdentitySecurityConflictException)
        {
            throw new ShiftEntityException(new Message(Loc["Conflict"], Loc["This user changed meanwhile. Reload the user and try again."]), (int)HttpStatusCode.Conflict);
        }
        catch (IdentitySecurityUnavailableException)
        {
            throw new ShiftEntityException(new Message(Loc["Error"], Loc["The change could not be saved. Please wait and try again."]), (int)HttpStatusCode.ServiceUnavailable);
        }
        finally
        {
            if (owned is not null)
                await owned.DisposeAsync();
        }
    }

    /// <summary>
    /// Gives every selected user except the built-in ones a new random password.
    /// </summary>
    /// <param name="enforceChange">
    /// Ask the users to change the password at next sign-in. Null applies the configured default
    /// (<c>Security.RequirePasswordChange</c>), which never applies to an account that allows device sign-in. An
    /// explicit true for such an account refuses the whole save and names the accounts.
    /// </param>
    public IEnumerable<UserInfoDTO> AssignRandomPasswords(List<User> users, int passwordLength, bool? enforceChange)
    {
        var userInfos = new List<UserInfoDTO>();

        // The staged authority applies the shared new-password policy, so a generated password must satisfy it.
        if (authority is not null && passwordLength < NewPasswordPolicy.MinimumLength)
            throw new ShiftEntityException(new Message(Loc["Validation Error"],
                Loc["The password length must be at least {0}", NewPasswordPolicy.MinimumLength]));

        // An account that allows device sign-in never owes a password change at sign-in. The request is refused
        // before any password is generated, so nothing is written. The staged authority checks it again.
        if (enforceChange == true && users.Where(x => !x.IsProtected && x.AllowDeviceSignIn).Select(x => x.Username).ToList() is { Count: > 0 } deviceAccounts)
            throw new ShiftEntityException(new Message(Loc["Validation Error"], Loc[UserAccountChange.DeviceSignInPasswordChangeMessage],
                deviceAccounts.Select(x => new Message(x)).ToList()));

        foreach (var user in users)
        {
            if (user.IsProtected)
                continue;

            var password = PasswordGenerator.GeneratePassword(passwordLength);
            var requireChange = enforceChange ?? (configuration.Security.RequirePasswordChange && !user.AllowDeviceSignIn);

            if (authority is null)
            {
                var hash = HashService.GenerateHash(password);

                user.PasswordHash = hash.PasswordHash;
                user.Salt = hash.Salt;

                //Set flag to enforce password change
                user.RequireChangePassword = requireChange;

                // A password set by an administrator also ends a lock, as with the authority.
                user.LoginAttempts = 0;
                user.LockDownUntil = null;
            }
            else
            {
                // Hashed here, outside the save transaction; the credential is written only when the save admits it.
                RequireAdmission(new UserAccountChange
                {
                    User = user,
                    Password = HashService.GenerateVersionedHash(password),
                    RequireChangeAtNextLogin = requireChange
                });
            }

            var userInfo = user.ToInfoDTO();
            userInfo.PlainTextPassword = password;
            userInfos.Add(userInfo);
        }

        return userInfos;
    }

    public IEnumerable<User> VerifyPhonesAsync(List<User> users)
    {
        foreach (var user in users)
        {
            if (user.IsProtected)
                continue;

            if (string.IsNullOrWhiteSpace(user.Phone) || user.PhoneVerified)
                continue;

            if (authority is null)
                user.PhoneVerified = true;
            else
                RequireAdmission(new UserAccountChange { User = user, VerifyPhone = true });
        }

        return users;
    }

    public async Task<IEnumerable<(string Username, string Email, string Password)>> UserImportAsync(IEnumerable<UserImportUserDTO> userImports)
    {
        var reslut = new List<(string Username, string Email, string Password)>();

        var userImportsList = userImports.ToList();
        var usernames = userImportsList.Select(u => u.Username.ToLower()).ToList();
        var emails = userImportsList.Select(u => u.Email.ToLower()).ToList();

        var existingUsers = await db.Users
            .Where(u => !u.IsDeleted && (usernames.Contains(u.Username.ToLower()) || emails.Contains(u.Email.ToLower())))
            .Select(u => new { u.Username, u.Email })
            .ToListAsync();

        var existingUsernames = existingUsers.Select(u => u.Username.ToLower()).ToHashSet();
        var existingEmails = existingUsers.Select(u => u.Email.ToLower()).ToHashSet();

        var filteredUserImports = userImportsList
            .Where(u => !existingUsernames.Contains(u.Username.ToLower()) && !existingEmails.Contains(u.Email.ToLower()))
            .ToList();

        foreach (var userImport in filteredUserImports)
        {
            var password = PasswordGenerator.GeneratePassword(20);

            var userDto = new UserDTO
            {
                FullName = userImport.FullName,
                Username = userImport.Username,
                Phone = userImport.Phone,
                Email = userImport.Email,
                BirthDate = userImport.BirthDate,
                CompanyBranchID = new ShiftEntitySelectDTO { Value = userImport.CompanyBranchID },
                Password = password,
                IsActive = true,
                // Import keeps its previous behaviour: the configured default decides the forced change, and the
                // imported address is marked verified below, so no verification link is sent. An imported account
                // never allows device sign-in, so the default can apply to every one of them.
                RequireChangeAtNextLogin = configuration.Security.RequirePasswordChange,
                SendVerification = false,
            };

            // Routes through the base UpsertAsync → the User entity's IUpsertsShiftRepository hook → Base(). Base()
            // maps + audits + guards but does NOT dbSet.Add (only the CRUD handler does), so the explicit Add below
            // is still required for this direct call. With the staged authority the hook also queues the created row,
            // so its security state is recorded in the same save.
            var user = await UpsertAsync(new User(), userDto, ActionTypes.Insert, userId: null, idempotencyKey: null, disableDefaultDataLevelAccess: false, disableGlobalFilters: false);
            user.EmailVerified = true;

            if(!string.IsNullOrWhiteSpace(user.Phone))
                user.PhoneVerified = true;

            db.Users.Add(user);

            reslut.Add((userImport.Username, userImport.Email, password));
        }

        return reslut;
    }
}
