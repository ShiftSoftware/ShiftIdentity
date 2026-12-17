using ShiftMapper;
using ShiftSoftware.ShiftIdentity.Auth.Accounts;
using ShiftSoftware.ShiftIdentity.Auth.Contracts;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Mapping;

/// <summary>
/// The members the endpoints own, kept out of every map: the endpoints set them themselves (the phone and email after
/// their checks, the password through the password service, the ID from the database), so a map carries only the fields a
/// host added. The password hash and salt are never read by a map either, so no answer can carry them.
/// </summary>
/// <remarks>
/// The endpoint classes name this pack, and it holds in every map of the host's project whose types are an account or one
/// of the package's requests and answers, a <c>CreateMap</c> of the host's included.
/// </remarks>
public sealed class AuthConversions : ShiftMapperConversions
{
    public AuthConversions()
    {
        IgnoreMember<IAuthAccount>(x => x.ID, MemberRole.Destination);
        IgnoreMember<IPasswordAuthAccount>(x => x.PasswordHash);
        IgnoreMember<IPasswordAuthAccount>(x => x.Salt);
        IgnoreMember<IPasswordAuthAccount>(x => x.RequireChangePassword, MemberRole.Destination);
        IgnoreMember<IPhoneAuthAccount>(x => x.Phone, MemberRole.Destination);
        IgnoreMember<IEmailAuthAccount>(x => x.Email, MemberRole.Destination);

        IgnoreMember<RegisterRequest>(x => x.Phone);
        IgnoreMember<RegisterRequest>(x => x.Email);
        IgnoreMember<RegisterRequest>(x => x.Password);
        IgnoreMember<RegisterRequest>(x => x.Code);
        IgnoreMember<RegisterRequest>(x => x.DeviceID);

        IgnoreMember<AccountResponse>(x => x.ID, MemberRole.Destination);
        IgnoreMember<AccountResponse>(x => x.Phone, MemberRole.Destination);
        IgnoreMember<AccountResponse>(x => x.Email, MemberRole.Destination);

        IgnoreMember<SessionView>(x => x.ID, MemberRole.Destination);
        IgnoreMember<SessionView>(x => x.Current, MemberRole.Destination);
        IgnoreMember<SessionView>(x => x.DeviceID, MemberRole.Destination);
        IgnoreMember<SessionView>(x => x.SignedInAt, MemberRole.Destination);
        IgnoreMember<SessionView>(x => x.LastSeenAt, MemberRole.Destination);
    }
}
