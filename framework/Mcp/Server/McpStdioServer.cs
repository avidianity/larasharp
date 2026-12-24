using ModelContextProtocol.Server;

namespace Larasharp.Framework.Mcp.Server;

/// <summary>Serves one client over a pair of streams until the input ends.</summary>
internal static class McpStdioServer
{
    public static async Task RunAsync(
        McpServerDefinition definition, IServiceProvider root, Stream input, Stream output, CancellationToken cancellationToken)
    {
        var options = new McpServerOptions { ScopeRequests = false };
        McpProtocolServer.Configure(options, definition, new McpOwnedScope(root, definition.LocalUser));
        var loggers = root.GetService<ILoggerFactory>();
        var transport = new StreamServerTransport(input, output, definition.Name, loggers);
        await using var transportLifetime = transport.ConfigureAwait(false);
        var server = McpServer.Create(transport, options, loggers, root);
        await using var serverLifetime = server.ConfigureAwait(false);
        await server.RunAsync(cancellationToken).ConfigureAwait(false);
    }
}
