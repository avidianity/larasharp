namespace Larasharp.Framework.Mcp;

/// <summary>A readable resource or resource template. Read URI variables with <see cref="McpRequest.Variable"/>.</summary>
public abstract class McpResource : McpPrimitive
{
    /// <summary>Reads the content, or returns null when the resource does not exist.</summary>
    protected internal abstract Task<McpContent?> ReadAsync(McpRequest request, CancellationToken cancellationToken);
}
