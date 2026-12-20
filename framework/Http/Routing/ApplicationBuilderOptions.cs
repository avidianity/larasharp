namespace Larasharp.Framework.Http.Routing;

/// <summary>Optional additions to the host, used by tests to register synthetic routes and services.</summary>
public sealed record ApplicationBuilderOptions
{
    /// <summary>Changes the HTTP framework settings.</summary>
    public Action<HttpOptions>? Options { get; init; }

    /// <summary>Registers extra services before the host is built.</summary>
    public Action<IServiceCollection>? Services { get; init; }

    /// <summary>Maps test fixtures outside the versioned group.</summary>
    public Action<WebApplication>? RootRoutes { get; init; }

    /// <summary>Maps extra routes on the <c>/v1</c> group.</summary>
    public Action<RouteGroupBuilder>? Routes { get; init; }
}
