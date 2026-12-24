using Larasharp.Framework.Console;
using Larasharp.Framework.Mcp.Server;

namespace Larasharp.Framework.Mcp.Commands;

/// <summary>Lists registered servers with their tools, resources, and prompts.</summary>
[CommandSignature("mcp:list", "List MCP servers, tools, resources, and prompts")]
internal sealed class McpListCommand(McpServerRegistry registry, IServiceProvider services) : ConsoleCommand
{
    private static readonly string[] Headers = ["Server", "Kind", "Name", "Ability", "Scopes", "Class"];

    public override Task<int> ExecuteAsync(ConsoleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (registry.All.Count == 0)
        {
            context.Output.Info("No MCP servers are registered.");
            return Task.FromResult(CommandExitCodes.Success);
        }

        foreach (var server in registry.All)
            server.Catalog(services);
        context.Output.Table(Headers, registry.All.SelectMany(Rows));
        return Task.FromResult(CommandExitCodes.Success);
    }

    private static IEnumerable<IReadOnlyList<string>> Rows(McpServerDefinition server) =>
        server.Tools.All.Select(entry => Row(server, "tool", entry))
            .Concat(server.Resources.All.Select(entry => Row(server, "resource", entry)))
            .Concat(server.Prompts.All.Select(entry => Row(server, "prompt", entry)));

    private static string[] Row<TAttribute>(McpServerDefinition server, string kind, McpEntry<TAttribute> entry)
        where TAttribute : McpPrimitiveAttribute =>
        [server.Name, kind, entry.Key, entry.Attribute.Ability ?? "-", entry.Attribute.Scopes is [] ? "-" : string.Join(' ', entry.Attribute.Scopes), entry.Type.Name];
}
