using Larasharp.Framework.Mcp.Schema;
using ModelContextProtocol.Protocol;
using System.Text.Json;

namespace Larasharp.Framework.Mcp;

/// <summary>A tool with typed input and typed structured output. Clients receive the output schema.</summary>
/// <typeparam name="TInput">The input record. It needs a registered validator when it has properties.</typeparam>
/// <typeparam name="TOutput">The output record. It must serialize to a JSON object.</typeparam>
public abstract class McpStructuredTool<TInput, TOutput> : McpTypedTool<TInput>
    where TInput : class
    where TOutput : class
{
    /// <summary>Handles one call with validated input. Return the output or an <see cref="McpResult"/> error.</summary>
    protected abstract Task<McpStructuredResult<TOutput>> HandleAsync(
        TInput input, McpRequest request, CancellationToken cancellationToken);

    internal sealed override JsonElement? OutputSchema(McpTypes types) => types.OutputSchema<TOutput>();

    private protected sealed override async Task<CallToolResult> RunAsync(
        McpTypes types, TInput input, McpRequest request, CancellationToken cancellationToken) =>
        (await HandleAsync(input, request, cancellationToken).ConfigureAwait(false)).ToProtocol(types.Get<TOutput>());
}
