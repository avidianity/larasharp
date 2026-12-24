using Larasharp.Framework.Mcp.Schema;
using ModelContextProtocol.Protocol;

namespace Larasharp.Framework.Mcp;

/// <summary>A tool with typed, validated input. Use <see cref="McpNoInput"/> for a tool without arguments.</summary>
/// <typeparam name="TInput">The input record. It needs a registered validator when it has properties.</typeparam>
public abstract class McpTool<TInput> : McpTypedTool<TInput>
    where TInput : class
{
    /// <summary>Handles one call with validated input.</summary>
    protected abstract Task<McpResult> HandleAsync(TInput input, McpRequest request, CancellationToken cancellationToken);

    private protected sealed override async Task<CallToolResult> RunAsync(
        McpTypes types, TInput input, McpRequest request, CancellationToken cancellationToken) =>
        (await HandleAsync(input, request, cancellationToken).ConfigureAwait(false)).ToProtocol();
}
