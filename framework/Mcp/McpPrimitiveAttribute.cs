using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Mcp;

/// <summary>Holds what tools, resources, and prompts declare in common.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public abstract class McpPrimitiveAttribute(string name, string description) : Attribute
{
    /// <summary>Gets the name that clients use.</summary>
    public string Name { get; } = name;

    /// <summary>Gets the description that the model reads.</summary>
    public string Description { get; } = description;

    /// <summary>Gets the title shown to people.</summary>
    public string? Title { get; init; }

    /// <summary>Gets the gate ability the caller needs. Callers without it neither see nor reach the primitive.</summary>
    public string? Ability { get; init; }

    /// <summary>Gets the OAuth scopes the token needs. Only servers with OAuth may declare them, or stdio-only servers, which ignore them.</summary>
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "C# attribute named properties require array types for collection arguments.")]
    public string[] Scopes { get; init; } = [];
}
