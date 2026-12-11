namespace ShiftSoftware.ShiftIdentity.Auth.Identifiers;

/// <summary>
/// Finds accounts by their sign-in identifiers, for a sign-in and for a change of identifier. The package implements it
/// over its own table (<see cref="AuthIdentifiers"/>); a host with identifiers of its own (ShiftIdentity's username and
/// email columns) implements it over those. Each implementation normalises the value it is given in its own way.
/// </summary>
public interface IAuthIdentifierLookup
{
    /// <summary>
    /// The account the identifier belongs to, or null when none does, or when the value is not an identifier of that
    /// kind or the host does not accept the kind.
    /// </summary>
    /// <param name="kind">What the value is.</param>
    /// <param name="value">The value as the person typed it.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<AuthIdentifierMatch?> FindAsync(AuthIdentifierKind kind, string value, CancellationToken cancellationToken);

    /// <summary>
    /// Whether the identifier belongs to an account other than <paramref name="exceptAccountID"/>, under any kind. Called
    /// inside the host's transaction, which it holds against a concurrent assignment of the same key until it ends. A value
    /// that is not an identifier of the kind counts as in use, so it is never assigned.
    /// </summary>
    /// <param name="kind">What the value is.</param>
    /// <param name="value">The value as the person typed it.</param>
    /// <param name="exceptAccountID">The account the value is proposed for.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<bool> InUseAsync(AuthIdentifierKind kind, string value, long exceptAccountID, CancellationToken cancellationToken);
}
