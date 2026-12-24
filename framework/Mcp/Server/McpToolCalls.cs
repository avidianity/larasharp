using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Larasharp.Framework.Mcp.Server;

/// <summary>Answers <c>tools/call</c> requests.</summary>
internal static class McpToolCalls
{
    public static Task<CallToolResult> CallAsync(McpInvocation call, CallToolRequestParams parameters, CancellationToken cancellationToken)
    {
        var entry = call.Server.Tools.Find(parameters.Name);
        return McpOperation.RunAsync(
            call, "tools/call", () => entry?.Key, () => InvokeAsync(call, entry, parameters, cancellationToken), cancellationToken, result => result.IsError == true);
    }

    private static async Task<CallToolResult> InvokeAsync(
        McpInvocation call, McpEntry<McpToolAttribute>? entry, CallToolRequestParams parameters, CancellationToken cancellationToken)
    {
        // A hidden tool answers like a missing one, so callers cannot probe for it.
        if (entry is null)
            throw Unknown(parameters.Name);
        try
        {
            var request = call.Request();
            var tool = (McpToolBase)entry.Resolve(call.Services);
            return await McpAccess.AllowsAsync(tool, entry.Attribute, call, request, cancellationToken).ConfigureAwait(false)
                ? await tool.CallAsync(call.Server.Types, call.Services, parameters.Arguments, request, cancellationToken).ConfigureAwait(false)
                : throw Unknown(parameters.Name);
        }
        catch (Exception error) when (error is not McpException && !cancellationToken.IsCancellationRequested)
        {
            var failure = await McpFailure.FromAsync(error, call, entry.Key, cancellationToken).ConfigureAwait(false);
            return McpResult.Error(failure.Message).ToProtocol();
        }
    }

    private static McpProtocolException Unknown(string name) => new($"Unknown tool: {name}", McpErrorCode.InvalidParams);
}
