using Larasharp.Framework.Mcp.Schema;
using ModelContextProtocol.Protocol;
using System.Text.Json;

namespace Larasharp.Framework.Mcp;

/// <summary>Non-generic base of tools. Derive from <see cref="McpTool{TInput}"/> or <see cref="McpStructuredTool{TInput, TOutput}"/>.</summary>
public abstract class McpToolBase : McpPrimitive
{
    private protected McpToolBase()
    {
    }

    internal abstract JsonElement InputSchema(McpTypes types, IServiceProvider services);

    internal virtual JsonElement? OutputSchema(McpTypes types) => null;

    internal abstract Task<CallToolResult> CallAsync(
        McpTypes types,
        IServiceProvider services,
        IDictionary<string, JsonElement>? arguments,
        McpRequest request,
        CancellationToken cancellationToken);
}
