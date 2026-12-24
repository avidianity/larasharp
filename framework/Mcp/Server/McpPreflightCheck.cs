using Larasharp.Framework.Http.Contracts;

namespace Larasharp.Framework.Mcp.Server;

/// <summary>Builds every server description before the application listens, so a wrong definition stops startup.</summary>
internal sealed class McpPreflightCheck(McpServerRegistry registry) : IPreflightCheck
{
    public Task CheckAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        foreach (var server in registry.All)
            server.Catalog(services);
        return Task.CompletedTask;
    }
}
