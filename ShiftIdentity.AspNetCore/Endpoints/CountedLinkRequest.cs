namespace ShiftSoftware.ShiftIdentity.AspNetCore.Endpoints;

/// <summary>
/// Marks a route that takes a link or a code from outside: a link of an email, or the answer of a sign-in provider. Its
/// requests count against the limit of such requests for one network address. The mark is on the route and not on the text
/// of the address, so every spelling that reaches the route counts.
/// </summary>
internal sealed class CountedLinkRequest
{
    internal static CountedLinkRequest Mark { get; } = new();
}
