using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Larasharp.Framework.Mcp.Server;

/// <summary>Connects a server definition to the protocol library.</summary>
internal static class McpProtocolServer
{
    public static void Configure(McpServerOptions options, McpServerDefinition server, McpCallScope scope)
    {
        options.ServerInfo = new Implementation { Name = server.Name, Title = server.Title, Version = server.Version };
        options.ServerInstructions = server.Instructions;
        var handlers = options.Handlers;
        if (server.Tools.Count > 0)
        {
            handlers.ListToolsHandler = Handle<ListToolsRequestParams, ListToolsResult>(server, scope, McpListCalls.ToolsAsync);
            handlers.CallToolHandler = Handle<CallToolRequestParams, CallToolResult>(server, scope, McpToolCalls.CallAsync);
        }

        if (server.Resources.Count > 0)
        {
            handlers.ListResourcesHandler = Handle<ListResourcesRequestParams, ListResourcesResult>(server, scope, McpListCalls.ResourcesAsync);
            handlers.ListResourceTemplatesHandler =
                Handle<ListResourceTemplatesRequestParams, ListResourceTemplatesResult>(server, scope, McpListCalls.TemplatesAsync);
            handlers.ReadResourceHandler = Handle<ReadResourceRequestParams, ReadResourceResult>(server, scope, McpResourceCalls.ReadAsync);
        }

        if (server.Prompts.Count > 0)
        {
            handlers.ListPromptsHandler = Handle<ListPromptsRequestParams, ListPromptsResult>(server, scope, McpListCalls.PromptsAsync);
            handlers.GetPromptHandler = Handle<GetPromptRequestParams, GetPromptResult>(server, scope, McpPromptCalls.GetAsync);
        }
    }

    private static McpRequestHandler<TParams, TResult> Handle<TParams, TResult>(
        McpServerDefinition server, McpCallScope scope, Func<McpInvocation, TParams, CancellationToken, Task<TResult>> handle)
        where TParams : RequestParams =>
        async (request, cancellationToken) => await scope.RunAsync((services, user, scopes) =>
        {
            var token = request.Params?.ProgressToken;
            var call = new McpInvocation(server, services, user, scopes, request.Server.NegotiatedProtocolVersion, token is null
                ? null
                : (value, cancellation) => request.Server.NotifyProgressAsync(token.Value, value, cancellationToken: cancellation));
            return handle(call, request.Params!, cancellationToken);
        }, cancellationToken).ConfigureAwait(false);
}
