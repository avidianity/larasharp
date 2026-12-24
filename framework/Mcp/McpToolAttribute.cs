namespace Larasharp.Framework.Mcp;

/// <summary>Names a tool and describes its behavior to clients.</summary>
public sealed class McpToolAttribute(string name, string description) : McpPrimitiveAttribute(name, description)
{
    /// <summary>Gets a value indicating whether the tool changes nothing.</summary>
    public bool ReadOnly { get; init; }

    /// <summary>Gets a value indicating whether the tool may delete or overwrite data. Ignored for read-only tools.</summary>
    public bool Destructive { get; init; } = true;

    /// <summary>Gets a value indicating whether repeating a call with the same arguments has no further effect.</summary>
    public bool Idempotent { get; init; }

    /// <summary>Gets a value indicating whether the tool reaches systems outside the application.</summary>
    public bool OpenWorld { get; init; } = true;
}
