using ShiftSoftware.ShiftIdentity.Auth.Identifiers;

namespace ShiftSoftware.ShiftIdentity.Auth.AspNetCore.Endpoints.Account;

/// <summary>A phone or an email of a request, checked.</summary>
/// <param name="Kind">Which of the two.</param>
/// <param name="Value">The phone normalised, or the email as typed without its surrounding spaces.</param>
/// <param name="Field">The request's member it came from, for a refusal about it.</param>
internal sealed record AuthDestination(AuthIdentifierKind Kind, string Value, string Field);
