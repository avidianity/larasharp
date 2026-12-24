using Larasharp.Framework.Mcp.Schema;
using ModelContextProtocol.Protocol;
using System.Text.Json;

namespace Larasharp.Framework.Mcp;

/// <summary>Binds and validates tool input. Derive from <see cref="McpTool{TInput}"/> or <see cref="McpStructuredTool{TInput, TOutput}"/>.</summary>
/// <typeparam name="TInput">The input record. It needs a registered validator when it has properties.</typeparam>
public abstract class McpTypedTool<TInput> : McpToolBase
    where TInput : class
{
    private protected McpTypedTool()
    {
    }

    internal sealed override JsonElement InputSchema(McpTypes types, IServiceProvider services) =>
        McpInputSchema.Create<TInput>(types, services);

    internal sealed override async Task<CallToolResult> CallAsync(
        McpTypes types,
        IServiceProvider services,
        IDictionary<string, JsonElement>? arguments,
        McpRequest request,
        CancellationToken cancellationToken)
    {
        var input = await McpInput.BindAsync<TInput>(types.Options, types, services, arguments, cancellationToken).ConfigureAwait(false);
        return await RunAsync(types, input, request, cancellationToken).ConfigureAwait(false);
    }

    private protected abstract Task<CallToolResult> RunAsync(
        McpTypes types, TInput input, McpRequest request, CancellationToken cancellationToken);
}
