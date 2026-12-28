using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Mcp.Server;

namespace Larasharp.Framework.Mcp.Commands;

/// <summary>Serves one MCP server to a local client over standard input and output.</summary>
[CommandSignature("mcp:serve {server? : The server name; optional when only one is registered}", "Serve an MCP server over stdio")]
internal sealed class McpServeCommand(McpServerRegistry registry, IServiceProvider services) : ConsoleCommand, IStandardStreamCommand
{
    public override async Task<int> ExecuteAsync(ConsoleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var server = context.Argument("server") is { } name ? Named(name) : Only();
        server.Catalog(services);
        var input = System.Console.OpenStandardInput();
        await using var inputLifetime = input.ConfigureAwait(false);
        var output = System.Console.OpenStandardOutput();
        await using var outputLifetime = output.ConfigureAwait(false);
        await McpStdioServer.RunAsync(server, services, input, output, context.CancellationToken).ConfigureAwait(false);
        return CommandExitCodes.Success;
    }

    private McpServerDefinition Named(string name) =>
        registry.All.FirstOrDefault(server => string.Equals(server.Name, name, StringComparison.Ordinal))
        ?? throw new CommandFailedException($"No MCP server is named '{name}'. Run mcp:list to see the registered servers.");

    private McpServerDefinition Only() =>
        registry.All.Count == 1
            ? registry.All.First()
            : throw new CommandFailedException($"Name one of the {registry.All.Count} registered MCP servers. Run mcp:list to see them.");
}
