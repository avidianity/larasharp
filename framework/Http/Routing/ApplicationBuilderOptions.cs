using Larasharp.Framework.OpenApi;

namespace Larasharp.Framework.Http.Routing;

/// <summary>Optional additions to the host, used by tests to register synthetic routes and services.</summary>
public sealed record ApplicationBuilderOptions
{
    /// <summary>Changes the HTTP framework settings.</summary>
    public Action<HttpOptions>? Options { get; init; }

    /// <summary>Registers extra services before the host is built.</summary>
    public Action<IServiceCollection>? Services { get; init; }

    /// <summary>Registers application middleware after routing and before rate limiting.</summary>
    public Action<IApplicationBuilder>? Middleware { get; init; }

    /// <summary>Maps test fixtures outside the optional group.</summary>
    public Action<WebApplication>? RootRoutes { get; init; }

    public OpenApiSettings? OpenApi { get; init; }

    public string RoutePrefix { get; init; } = string.Empty;

    /// <summary>Maps test fixtures on a caller-selected route group.</summary>
    public Action<RouteGroupBuilder>? Routes { get; init; }
}
