using Microsoft.EntityFrameworkCore;

namespace ShiftSoftware.ShiftIdentity.Auth.Accounts;

/// <summary>Puts the columns of <see cref="AuthAccount{T}"/> into a host's model.</summary>
public static class AuthAccountModel
{
    /// <summary>The longest phone number: the length a request takes.</summary>
    public const int PhoneMaxLength = 32;

    /// <summary>The longest email address: the length a request takes.</summary>
    public const int EmailMaxLength = 256;

    /// <summary>Fits a hash of today (41 bytes) and one from before version 1 (64 bytes).</summary>
    public const int PasswordHashMaxLength = 64;

    /// <summary>Fits a salt of today (16 bytes) and one from before version 1 (up to 128 bytes).</summary>
    public const int SaltMaxLength = 128;

    /// <summary>
    /// Maps the columns <typeparamref name="TAccount"/> has from <see cref="AuthAccount{T}"/>: their lengths, and
    /// <see cref="IAuthAccount.CanSignIn"/> kept out of the table. The host's own columns and the table's name stay the
    /// host's. What the host sets after this call wins.
    /// </summary>
    /// <remarks>
    /// No unique index on the phone or the email: the identifier table already holds one account per phone or email,
    /// in a normalized form.
    /// </remarks>
    public static ModelBuilder ConfigureAuthAccount<TAccount>(this ModelBuilder builder)
        where TAccount : AuthAccount<TAccount>
    {
        ArgumentNullException.ThrowIfNull(builder);

        var entity = builder.Entity<TAccount>();

        entity.Property(x => x.Phone).HasMaxLength(PhoneMaxLength);
        entity.Property(x => x.Email).HasMaxLength(EmailMaxLength);
        entity.Property(x => x.PasswordHash).HasMaxLength(PasswordHashMaxLength);
        entity.Property(x => x.Salt).HasMaxLength(SaltMaxLength);

        entity.Ignore(x => x.CanSignIn);

        return builder;
    }
}
