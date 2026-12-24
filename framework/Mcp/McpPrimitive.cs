namespace Larasharp.Framework.Mcp;

/// <summary>Base of every tool, resource, and prompt. Each call resolves a new instance from the call's service scope.</summary>
public abstract class McpPrimitive
{
    private protected McpPrimitive()
    {
    }

    /// <summary>Decides whether the caller may see and use this primitive. Runs for lists and for calls.</summary>
    protected internal virtual ValueTask<bool> AuthorizeAsync(McpRequest request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(true);
}
