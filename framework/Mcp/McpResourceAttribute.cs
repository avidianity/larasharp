namespace Larasharp.Framework.Mcp;

/// <summary>Names a resource and its URI. A URI with <c>{name}</c> variables declares a resource template.</summary>
public sealed class McpResourceAttribute(string pattern, string name, string description) : McpPrimitiveAttribute(name, description)
{
    /// <summary>Gets the URI or URI template.</summary>
    public string Pattern { get; } = pattern;

    /// <summary>Gets the media type of the content.</summary>
    public string? MimeType { get; init; }
}
