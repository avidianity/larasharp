using Larasharp.Framework.Mcp.Schema;
using ModelContextProtocol.Protocol;
using System.Text.Json;

namespace Larasharp.Framework.Mcp;

/// <summary>A prompt with typed, validated arguments. Use <see cref="McpNoInput"/> for a prompt without arguments.</summary>
/// <typeparam name="TInput">The argument record. Clients send every argument as a string.</typeparam>
public abstract class McpPrompt<TInput> : McpPromptBase
    where TInput : class
{
    /// <summary>Builds the messages for validated arguments.</summary>
    protected abstract Task<McpPromptResult> HandleAsync(TInput input, McpRequest request, CancellationToken cancellationToken);

    internal sealed override IList<PromptArgument> Arguments(McpTypes types, IServiceProvider services) =>
        McpPromptArguments.From<TInput>(McpInputSchema.Create<TInput>(types, services));

    internal sealed override async Task<McpPromptResult> GetAsync(
        McpTypes types,
        IServiceProvider services,
        IDictionary<string, JsonElement>? arguments,
        McpRequest request,
        CancellationToken cancellationToken)
    {
        var input = await McpInput.BindAsync<TInput>(types.PromptOptions, types, services, arguments, cancellationToken).ConfigureAwait(false);
        return await HandleAsync(input, request, cancellationToken).ConfigureAwait(false);
    }
}
