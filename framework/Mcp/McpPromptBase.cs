using Larasharp.Framework.Mcp.Schema;
using ModelContextProtocol.Protocol;
using System.Text.Json;

namespace Larasharp.Framework.Mcp;

/// <summary>Non-generic base of prompts. Derive from <see cref="McpPrompt{TInput}"/>.</summary>
public abstract class McpPromptBase : McpPrimitive
{
    private protected McpPromptBase()
    {
    }

    internal abstract IList<PromptArgument> Arguments(McpTypes types, IServiceProvider services);

    internal abstract Task<McpPromptResult> GetAsync(
        McpTypes types,
        IServiceProvider services,
        IDictionary<string, JsonElement>? arguments,
        McpRequest request,
        CancellationToken cancellationToken);
}
