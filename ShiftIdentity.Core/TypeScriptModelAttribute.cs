using System;

namespace ShiftSoftware.ShiftIdentity.Core;

/// <summary>
/// Marks a type Login JS uses, so that clients/LoginJsGenerator writes it, and every type it reaches, to TypeScript.
/// A static class of string constants is written as a TypeScript object of the same constants.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class TypeScriptModelAttribute : Attribute;
