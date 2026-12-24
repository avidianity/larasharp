using Larasharp.Framework.Mcp.Server;
using ModelContextProtocol.Server;

namespace Larasharp.Framework.Mcp.Endpoints;

/// <summary>Maps MCP servers onto routes.</summary>
public static class McpEndpoint
{
    /// <summary>
    /// Serves a registered MCP server over Streamable HTTP. With OAuth it also maps the protected resource metadata.
    /// Map it at the root, not inside a route group, so the metadata address matches the route.
    /// </summary>
    public static IEndpointConventionBuilder MapMcpServer(this IEndpointRouteBuilder endpoints, string pattern, string server)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        var definition = McpServerRegistry.From(endpoints.ServiceProvider).Get(server);
        var gate = new McpHttpGate(definition, McpProtectedResource.Create(definition, pattern, endpoints.ServiceProvider), endpoints.ServiceProvider);
        gate.Resource?.Map(endpoints);
        var endpoint = endpoints.MapMcp(pattern);
        endpoint.Add(builder =>
        {
            builder.Metadata.Add(new McpEndpointMetadata(definition));
            var next = builder.RequestDelegate!;
            builder.RequestDelegate = context => gate.InvokeAsync(context, next);
        });
        return endpoint;
    }

    internal static Task ConfigureAsync(HttpContext context, McpServerOptions options, CancellationToken cancellationToken)
    {
        var metadata = context.GetEndpoint()?.Metadata.GetMetadata<McpEndpointMetadata>()
            ?? throw new InvalidOperationException("Map MCP servers with MapMcpServer(pattern, name).");
        McpProtocolServer.Configure(options, metadata.Server, new McpHttpScope(context));
        return Task.CompletedTask;
    }
}
