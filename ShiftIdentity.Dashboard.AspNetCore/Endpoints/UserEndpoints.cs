using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShiftSoftware.ShiftEntity.Core;
using ShiftSoftware.ShiftEntity.Core.Services;
using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftEntity.Model.Dtos;
using ShiftSoftware.ShiftEntity.Web;
using ShiftSoftware.ShiftIdentity.Core;
using ShiftSoftware.ShiftIdentity.Core.DTOs.User;
using ShiftSoftware.ShiftIdentity.Core.Localization;
using ShiftSoftware.ShiftIdentity.Data.Entities;
using ShiftSoftware.ShiftIdentity.Data;
using ShiftSoftware.ShiftIdentity.Data.Repositories;
using ShiftSoftware.TypeAuth.AspNetCore.EndpointFilters;
using ShiftSoftware.TypeAuth.Core;
using System.Net;
using ShiftSoftware.ShiftIdentity.Data.Mappers;

namespace ShiftSoftware.ShiftIdentity.Dashboard.AspNetCore.Endpoints;

// The User feature's CUSTOM (non-CRUD) endpoints — the 6 that used to live on IdentityUserController alongside its
// base CRUD. Base CRUD is now attribute-driven (on the User entity, through UserRepository); these sit on the same
// "api/IdentityUser" prefix as sibling minimal APIs. Routes + verbs + TypeAuth gates are byte-identical to the old
// controller actions. Composed into the dashboard by MapShiftIdentityDashboard().
internal static class UserEndpoints
{
    public static IEndpointRouteBuilder MapUserEndpoints(this IEndpointRouteBuilder app)
    {
        // GET api/IdentityUser/{key}/EffectivePermissions — Users Read (filter) AND-gated with AccessTrees Read (body).
        app.MapGet("api/IdentityUser/{key}/EffectivePermissions",
            async (string key, UserRepository userRepo, ITypeAuthService typeAuth, IHashIdService hashIdService) =>
            {
                // AND-gate against AccessTrees Read (the RequireTypeAuthRead filter handles Users Read).
                if (!typeAuth.CanRead(ShiftIdentityActions.AccessTrees))
                    return Results.Json(new ShiftEntityResponse<UserEffectivePermissionsDTO>
                    {
                        Message = new Message("Forbidden", "Read access to both Users and Access Trees is required.")
                    }, statusCode: (int)HttpStatusCode.Forbidden);

                var userId = hashIdService.Decode<UserDTO>(key);

                var accessTrees = await userRepo.GetEffectiveAccessTreesAsync(userId);

                return Results.Ok(new ShiftEntityResponse<UserEffectivePermissionsDTO>(new UserEffectivePermissionsDTO
                {
                    AccessTrees = accessTrees,
                }));
            })
            .RequireTypeAuthRead(ShiftIdentityActions.Users);

        // POST api/IdentityUser/AssignRandomPasswords — Users Write.
        app.MapPost("api/IdentityUser/AssignRandomPasswords",
            async (SelectStateDTO<UserListDTO> ids,
                   HttpContext httpContext,
                   UserRepository userRepo,
                   [FromQuery(Name = "shareWithUser")] bool? shareWithUser,
                   [FromQuery(Name = "passwordLength")] int? passwordLength,
                   [FromQuery(Name = "requireChangeAtNextLogin")] bool? requireChangeAtNextLogin,
                   IEnumerable<ISendUserInfo>? sendUserInfos) =>
            {
                // AssignRandomPasswords already returns UserInfoDTO (it is the only thing that knows the generated
                // plaintext password). This used to round-trip that through AutoMapper as a UserInfoDTO ->
                // UserInfoDTO identity map, which copied every member onto fresh instances to no purpose.
                // The forced change at next sign-in is the caller's per-request choice (the reset dialog's checkbox);
                // a caller that sends no choice keeps the configured default, except for accounts that allow device
                // sign-in. With the staged authority the save admits every credential in one transaction; a refusal
                // returns the envelope message. A step after the commit that fails leaves the new passwords committed,
                // so they are answered all the same: without them the users would be locked out.
                IEnumerable<UserInfoDTO> userInfos;
                ShiftSoftware.ShiftEntity.EFCore.AfterCommitException? saved;
                try
                {
                    var users = await GetSelectedUsersAsync(httpContext, ids);

                    // Without the authority: refused as a whole, naming the users, when the admin doesn't cover any
                    // of them (review F16). The authority checks the same from current data in the save.
                    if (!userRepo.UsesAuthority)
                        await RefuseUncoveredAsync(httpContext, users);

                    userInfos = userRepo.AssignRandomPasswords(users, passwordLength ?? 20, requireChangeAtNextLogin);

                    saved = await SaveAnswer.SaveAsync(userRepo, httpContext);
                }
                catch (ShiftEntityException ex)
                {
                    return Results.Json(new ShiftEntityResponse<IEnumerable<UserInfoDTO>> { Message = ex.Message, Additional = ex.AdditionalData }, statusCode: ex.HttpStatusCode);
                }

                if (shareWithUser ?? false)
                {
                    if (sendUserInfos != null)
                        foreach (var sendUserInfo in sendUserInfos)
                            await sendUserInfo.SendUserInfoAsync(userInfos);
                }

                return Results.Ok(SaveAnswer.With(new ShiftEntityResponse<IEnumerable<UserInfoDTO>>
                {
                    Additional = new Dictionary<string, object>
                    {
                        ["Users"] = userInfos,
                    }
                }, saved));
            })
            .RequireTypeAuthWrite(ShiftIdentityActions.Users);

        // POST api/IdentityUser/ResetTotp — Users Write, without the identity authority only: the direct column write,
        // after which the user signs in with the password. With the authority the route refuses and changes nothing.
        // There an administrator turns MFA off, or recovers a lost authenticator, from the user form, each with the
        // Manage MFA Recovery permission and an identity-check note; a bulk reset had neither and locked users out.
        app.MapPost("api/IdentityUser/ResetTotp",
            async (SelectStateDTO<UserListDTO> ids, HttpContext httpContext, UserRepository userRepo) =>
            {
                if (userRepo.UsesAuthority)
                    return Results.Json(new ShiftEntityResponse<IEnumerable<UserInfoDTO>>
                    {
                        Message = new Message("Reset TOTP", "This host uses the identity authority. Open the user and choose Turn off MFA, or Recover authenticator for a lost phone.")
                    }, statusCode: (int)HttpStatusCode.BadRequest);

                List<User> users;
                ShiftSoftware.ShiftEntity.EFCore.AfterCommitException? saved;

                try
                {
                    users = await GetSelectedUsersAsync(httpContext, ids);

                    // Refused as a whole, naming the users, when the admin doesn't cover any of them (review F16).
                    await RefuseUncoveredAsync(httpContext, users);

                    foreach (var user in users)
                        await userRepo.SetTotpSecret(null, user);

                    saved = await SaveAnswer.SaveAsync(userRepo, httpContext);
                }
                catch (ShiftEntityException ex)
                {
                    return Results.Json(new ShiftEntityResponse<IEnumerable<UserInfoDTO>> { Message = ex.Message, Additional = ex.AdditionalData }, statusCode: ex.HttpStatusCode);
                }

                return Results.Ok(SaveAnswer.With(new ShiftEntityResponse<IEnumerable<UserInfoDTO>>(users.ToInfoDTOs()), saved));
            })
            .RequireTypeAuthWrite(ShiftIdentityActions.Users);

        // POST api/IdentityUser/VerifyEmails — Users Write. Generates a SAS-token verification link per user and
        // sends it via the registered ISendEmailVerification providers.
        app.MapPost("api/IdentityUser/VerifyEmails",
            async (SelectStateDTO<UserListDTO> ids,
                   HttpContext httpContext,
                   UserRepository userRepo,
                   ShiftIdentityConfiguration options,
                   IHashIdService hashIdService,
                   LinkGenerator linkGenerator,
                   IEnumerable<ISendEmailVerification>? sendEmailVerifications) =>
            {
                List<User> users;

                try
                {
                    users = await GetSelectedUsersAsync(httpContext, ids);
                }
                catch (ShiftEntityException ex)
                {
                    return Results.Json(new ShiftEntityResponse<IEnumerable<UserInfoDTO>> { Message = ex.Message, Additional = ex.AdditionalData }, statusCode: ex.HttpStatusCode);
                }

                List<(User user, string fullUrl)> datas = new();

                // Temporary adapter for the deployed bulk contract; remove the SAS branch in Phase 6.
                // Each recipient is independent: an unconfirmed handoff cannot undo an earlier accepted one.
                if (userRepo.UsesAuthority)
                {
                    var delivery = new Dictionary<string, string>();
                    foreach (var user in users)
                        delivery[hashIdService.Encode<UserDTO>(user.ID)] =
                            (await userRepo.RequestVerificationAsync(user.ID, httpContext.RequestAborted)).ToString();
                    return Results.Ok(new ShiftEntityResponse<IEnumerable<UserInfoDTO>>(users.ToInfoDTOs())
                    {
                        Additional = new Dictionary<string, object> { ["EmailVerification"] = delivery },
                        Message = delivery.Values.Any(x => x != nameof(Data.Services.UserAccountDelivery.Requested))
                            ? new Message("Email verification", "Some requests could not be confirmed. Check the recipients' inboxes, wait and request fresh links for those missed.") : null
                    });
                }

                foreach (var user in users)
                {
                    if (user.EmailVerified || string.IsNullOrWhiteSpace(user.Email))
                        continue;

                    var encodedId = hashIdService.Encode<UserDTO>(user.ID);

                    // Link to the (now minimal-API) VerifyEmail endpoint by name, so this SAS uniqueId matches the
                    // one UserManagerEndpoints.VerifyEmail reconstructs on validation (both use GetPathByName).
                    var url = linkGenerator.GetPathByName(httpContext, UserManagerEndpoints.VerifyEmailRouteName, new { userId = encodedId });
                    var uniqueId = $"{url}-{user.Email}";
                    var (token, expires) = TokenService.GenerateSASToken(uniqueId, encodedId,
                        DateTime.UtcNow.AddSeconds(options.SASToken.ExpiresInSeconds), options.SASToken.Key);

                    string baseUrl = $"{httpContext.Request.Scheme}://{httpContext.Request.Host}";
                    var fullUrl = $"{baseUrl}{(baseUrl.EndsWith('/') ? baseUrl.Substring(0, baseUrl.Length - 1) : "")}{url}?expires={expires}&token={token}";

                    user.VerificationSASToken = token;

                    datas.Add((user, fullUrl));
                }

                // The tokens are committed even when a step after the commit fails, so the links still go out.
                var saved = await SaveAnswer.SaveAsync(userRepo, httpContext);

                foreach (var data in datas)
                    if (sendEmailVerifications is not null)
                        foreach (var sendEmailVerification in sendEmailVerifications)
                            await sendEmailVerification.SendEmailVerificationAsync(data.fullUrl, data.user.ToDataDTO());

                return Results.Ok(SaveAnswer.With(new ShiftEntityResponse<IEnumerable<UserInfoDTO>>(users.ToInfoDTOs()), saved));
            })
            .RequireTypeAuthWrite(ShiftIdentityActions.Users);

        // POST api/IdentityUser/VerifyPhones — Users Write.
        app.MapPost("api/IdentityUser/VerifyPhones",
            async (SelectStateDTO<UserListDTO> ids, HttpContext httpContext, UserRepository userRepo) =>
            {
                IEnumerable<User> users;
                ShiftSoftware.ShiftEntity.EFCore.AfterCommitException? saved;

                // With the staged authority the flag is written by the admitted save, so the rows are mapped after it.
                try
                {
                    users = userRepo.VerifyPhonesAsync(await GetSelectedUsersAsync(httpContext, ids));

                    saved = await SaveAnswer.SaveAsync(userRepo, httpContext);
                }
                catch (ShiftEntityException ex)
                {
                    return Results.Json(new ShiftEntityResponse<IEnumerable<UserListDTO>> { Message = ex.Message, Additional = ex.AdditionalData }, statusCode: ex.HttpStatusCode);
                }

                var userInfos = users.ToListDTOs();

                return Results.Ok(SaveAnswer.With(new ShiftEntityResponse<IEnumerable<UserListDTO>> { Entity = userInfos }, saved));
            })
            .RequireTypeAuthWrite(ShiftIdentityActions.Users);

        // POST api/IdentityUser/ImportUsers — Users Write + per-row Branch data-level check.
        app.MapPost("api/IdentityUser/ImportUsers",
            async (UserImportDTO userImport,
                   HttpContext httpContext,
                   UserRepository userRepo,
                   ITypeAuthService typeAuth,
                   IEnumerable<ISendUserInfo>? sendUserInfos) =>
            {
                ShiftSoftware.ShiftEntity.EFCore.AfterCommitException? saved;

                try
                {
                    var selfBranchId = httpContext.GetHashedCompanyBranchID()!;
                    foreach (var user in userImport.Users)
                        if (!typeAuth.CanRead(ShiftIdentityActions.DataLevelAccess.Branches, user.CompanyBranchID, selfBranchId))
                            throw new ShiftEntityException(new Message("Error", "Unauthorized"), (int)HttpStatusCode.Forbidden);

                    var users = await userRepo.UserImportAsync(userImport.Users);

                    // The users are committed even when a step after the commit fails, so their login info still goes.
                    saved = await SaveAnswer.SaveAsync(userRepo, httpContext);

                    if (userImport.SendLoginInfoByEmail)
                        if (sendUserInfos is not null)
                            foreach (var sendUserInfo in sendUserInfos)
                                await sendUserInfo.SendUserInfoAsync(users.Select(x => new UserInfoDTO
                                {
                                    Username = x.Username,
                                    PlainTextPassword = x.Password,
                                    Email = x.Email,
                                }));
                }
                catch (ShiftEntityException ex)
                {
                    return Results.Json(new ShiftEntityResponse<UserImportDTO>
                    {
                        Message = ex.Message,
                        Additional = ex.AdditionalData,
                    }, statusCode: ex.HttpStatusCode);
                }

                return Results.Ok(SaveAnswer.With(new ShiftEntityResponse<UserImportDTO> { Entity = userImport }, saved));
            })
            .RequireTypeAuthWrite(ShiftIdentityActions.Users);

        return app;
    }

    // A bulk change to users' credentials needs the admin to cover everything each selected user holds. One user not
    // covered refuses the whole request, before anything is changed, and the refusal names every such user.
    private static async Task RefuseUncoveredAsync(HttpContext httpContext, IEnumerable<User> users)
    {
        var services = httpContext.RequestServices;
        var uncovered = await UserCover.FindUncoveredAsync(services.GetRequiredService<ShiftIdentityDbContext>(),
            (services.GetRequiredService<ITypeAuthService>() as TypeAuthContext)!, users, httpContext.RequestAborted);

        if (uncovered.Count > 0)
        {
            var loc = services.GetRequiredService<ShiftIdentityLocalizer>();
            throw new ShiftEntityException(UserCover.Refusal(x => loc[x], uncovered, bulk: true), (int)HttpStatusCode.Forbidden);
        }
    }

    // Selected-entity resolution ported from ShiftEntitySecureControllerAsync.GetSelectedEntitiesAsync — the CRUD
    // handler is new()-able and resolves the repository (same request scope, so same tracked DbContext as the
    // injected UserRepository). The handler refuses a selection over the admin's GeneralActionTree.DataGridBulkActionLimit
    // with a 400 before a user is loaded. These are minimal API endpoints, which no MVC filter reaches: call it inside a try.
    private static async Task<List<User>> GetSelectedUsersAsync(HttpContext httpContext, SelectStateDTO<UserListDTO> ids)
    {
        var users = await new ShiftEntityCrudHandler<UserRepository, User, UserListDTO, UserDTO>().GetSelectedEntitiesAsync(httpContext, ids);
        if (!httpContext.RequestServices.GetRequiredService<UserRepository>().UsesAuthority) return users;
        var db = httpContext.RequestServices.GetRequiredService<ShiftIdentityDbContext>();
        var userIds = users.Select(x => x.ID).ToArray();
        var states = await db.Set<Data.Authentication.UserSecurityState>().Where(x => userIds.Contains(x.UserID))
            .ToDictionaryAsync(x => x.UserID, httpContext.RequestAborted);
        foreach (var user in users)
            user.SecurityState = states.GetValueOrDefault(user.ID);
        return users;
    }
}
