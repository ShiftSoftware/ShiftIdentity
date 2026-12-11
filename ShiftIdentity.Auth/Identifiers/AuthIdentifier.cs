namespace ShiftSoftware.ShiftIdentity.Auth.Identifiers;

/// <summary>What a sign-in identifier is. The values are stored; never renumber them.</summary>
public enum AuthIdentifierKind
{
    /// <summary>A name the account chose or was given.</summary>
    Username = 1,

    /// <summary>An email address.</summary>
    Email = 2,

    /// <summary>A phone number, normalised by ShiftEntity's phone number service.</summary>
    Phone = 3,
}

/// <summary>
/// One sign-in identifier of an account, in the package's table (<see cref="AuthIdentifierModel.ConfigureAuthIdentifiers{TAccount}"/>).
/// A key belongs to one account across every kind, and an account may have several of a kind (two phones).
/// </summary>
public sealed class AuthIdentifier
{
    /// <summary>The row's key.</summary>
    public long ID { get; set; }

    /// <summary>The account the identifier belongs to.</summary>
    public long AccountID { get; set; }

    /// <summary>What the identifier is.</summary>
    public AuthIdentifierKind Kind { get; set; }

    /// <summary>The normalised value (<see cref="AuthIdentifierKeys"/>), never the value as typed.</summary>
    public string Key { get; set; } = "";

    /// <summary>Whether the account has proven it holds the email or phone. A username is set verified.</summary>
    public bool Verified { get; set; }

    /// <summary>Refuses a lost update.</summary>
    public byte[] RowVersion { get; set; } = [];
}

/// <summary>The account an identifier belongs to, and whether it is verified.</summary>
/// <param name="AccountID">The account.</param>
/// <param name="Kind">What the identifier is.</param>
/// <param name="Verified">Whether the account has proven it holds the identifier.</param>
public sealed record AuthIdentifierMatch(long AccountID, AuthIdentifierKind Kind, bool Verified);
