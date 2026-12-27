using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Mcp.Commands;
using Larasharp.Framework.Mcp.Endpoints;
using Larasharp.Framework.Mcp.Server;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.AspNetCore;

[assembly: PackageProvider<Larasharp.Framework.Mcp.McpServiceProvider>]

namespace Larasharp.Framework.Mcp;

/// <summary>Registers the MCP protocol services and the <c>mcp:*</c> commands.</summary>
public sealed class McpServiceProvider : IServiceProviderModule, ICommandProvider
{
    private const string ProtocolCategory = "ModelContextProtocol";
    private const string ServerCategory = "ModelContextProtocol.Server.McpServer";

    /// <inheritdoc />
    public IReadOnlyList<CommandEntry> Commands { get; } = [typeof(McpListCommand), typeof(McpServeCommand)];

    /// <inheritdoc />
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddTelemetrySource(McpTelemetry.SourceName);

        // Below Warning the protocol library logs whole messages, and its server category logs resource URIs with errors.
        // Both can hold personal data. The dispatcher logs and reports every call itself.
        services.AddLogging(logging => logging
            .AddFilter(ProtocolCategory, LogLevel.Warning)
            .AddFilter(ServerCategory, LogLevel.None));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<McpServerRegistry>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPreflightCheck, McpPreflightCheck>());
        services.AddMcpServer().WithHttpTransport(http =>
        {
            http.SessionMode = HttpServerSessionMode.Stateless;
            http.ConfigureSessionOptions = McpEndpoint.ConfigureAsync;
        });
    }
}
