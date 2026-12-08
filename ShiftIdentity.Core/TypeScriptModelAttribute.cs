using System;

namespace ShiftSoftware.ShiftIdentity.Core;

/// <summary>
/// Marks a wire type that the JavaScript clients read. LoginJsGenerator writes it, and every type it refers to, to
/// TypeScript. On a static class it writes the class's string constants.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Enum, Inherited = false)]
public sealed class TypeScriptModelAttribute : Attribute
{
}
