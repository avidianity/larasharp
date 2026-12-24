using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Mcp;
using Larasharp.Framework.Mcp.Endpoints;

namespace Larasharp.Tests.McpHost;

/// <summary>A small application with MCP servers, used over HTTP, over stdio, and in process.</summary>
internal static class McpHostApplication
{
    public static ApplicationDefinition Configure() =>
        ApplicationDefinition.Create(typeof(McpHostApplication).Assembly)
            .WithProviders(() => [new McpServiceProvider(), new McpHostServiceProvider()])
            .WithRouting(api: web =>
            {
                web.MapMcpServer("/mcp/open", "open");
                web.MapMcpServer("/mcp/staff", "staff");
                web.MapMcpServer("/mcp/partners", "partners");
            });
}
