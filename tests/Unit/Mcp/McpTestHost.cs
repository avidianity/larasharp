using Larasharp.Framework.Authorization;
using Larasharp.Framework.Mcp;
using Larasharp.Framework.Testing;
using Larasharp.Framework.Validation;
using Larasharp.Tests.McpHost;

namespace Larasharp.Tests.Unit.Mcp;

/// <summary>Builds test applications with MCP registered.</summary>
internal static class McpTestHost
{
    /// <summary>Builds the MCP servers of the shared test application.</summary>
    public static TestApplication Build() => Create(services => new McpHostServiceProvider().Register(services)).Build();

    public static TestApplicationBuilder Create(Action<IServiceCollection> configure) => TestApplication.Create()
        .ConfigureServices(services =>
        {
            new AuthorizationServiceProvider().Register(services);
            new ValidationServiceProvider(typeof(McpHostApplication).Assembly).Register(services);
            new McpServiceProvider().Register(services);
            configure(services);
        });
}
