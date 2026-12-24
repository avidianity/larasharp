using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Larasharp.Framework.Mcp.Server;

/// <summary>Answers <c>prompts/get</c> requests.</summary>
internal static class McpPromptCalls
{
    public static Task<GetPromptResult> GetAsync(McpInvocation call, GetPromptRequestParams parameters, CancellationToken cancellationToken) =>
        GetAsync(call, call.Server.Prompts.Find(parameters.Name), parameters, cancellationToken);

    private static Task<GetPromptResult> GetAsync(
        McpInvocation call, McpEntry<McpPromptAttribute>? entry, GetPromptRequestParams parameters, CancellationToken cancellationToken) =>
        McpOperation.RunAsync(call, "prompts/get", () => entry?.Key, async () =>
        {
            var request = call.Request();
            if (entry?.Resolve(call.Services) is not McpPromptBase prompt
                || !await McpAccess.AllowsAsync(prompt, entry.Attribute, call, request, cancellationToken).ConfigureAwait(false))
                throw new McpProtocolException($"Unknown prompt: {parameters.Name}", McpErrorCode.InvalidParams);
            var result = await prompt.GetAsync(call.Server.Types, call.Services, parameters.Arguments, request, cancellationToken).ConfigureAwait(false);
            return new GetPromptResult { Description = entry.Attribute.Description, Messages = [.. result.Messages] };
        }, cancellationToken);
}
