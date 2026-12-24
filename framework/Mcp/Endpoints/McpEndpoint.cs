using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Mcp.Server;
using ModelContextProtocol.Server;

namespace Larasharp.Framework.Mcp.Endpoints;

/// <summary>Maps MCP servers onto routes.</summary>
public static partial class McpEndpoint
{
    /// <summary>
    /// Serves a registered MCP server over Streamable HTTP. With OAuth it also maps the protected resource metadata.
    /// Map it at the root, not inside a route group, so the metadata address matches the route.
    /// </summary>
    public static IEndpointConventionBuilder MapMcpServer(this IEndpointRouteBuilder endpoints, string pattern, string server)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        endpoints.NeedsIsolationScope(nameof(MapMcpServer));
        var definition = McpServerRegistry.From(endpoints.ServiceProvider).Get(server);
        if (definition.IsStdioOnly)
            throw new InvalidOperationException($"The MCP server '{server}' is StdioOnly(), so it cannot be mapped to a route.");
        WarnWhenOpen(definition, pattern, endpoints.ServiceProvider);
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

    /// <summary>Names a server that anyone may call. Local development and tests are expected to have some.</summary>
    private static void WarnWhenOpen(McpServerDefinition server, string route, IServiceProvider services)
    {
        if (server.Guards.Count == 0
            && !server.AllowsAnonymous
            && services.GetService<ApplicationOptions>() is { App: { IsLocal: false, IsTesting: false } }
            && services.GetService<ILoggerFactory>()?.CreateLogger(McpTelemetry.SourceName) is { } logger)
            Open(logger, server.Name, route);
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The MCP server '{Server}' at {Route} accepts callers without authentication. Add Guard(...), or AllowAnonymous() when this is intended.")]
    private static partial void Open(ILogger logger, string server, string route);

    internal static Task ConfigureAsync(HttpContext context, McpServerOptions options, CancellationToken cancellationToken)
    {
        var metadata = context.GetEndpoint()?.Metadata.GetMetadata<McpEndpointMetadata>()
            ?? throw new InvalidOperationException("Map MCP servers with MapMcpServer(pattern, name).");
        McpProtocolServer.Configure(options, metadata.Server, new McpHttpScope(context));
        return Task.CompletedTask;
    }
}
