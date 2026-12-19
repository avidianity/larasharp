namespace Larasharp.Platform.Http.Routing;

/// <summary>Optional additions to the host, used by tests to register synthetic routes and services.</summary>
internal sealed record ApiSetup
{
    /// <summary>Changes the HTTP framework settings.</summary>
    public Action<HttpOptions>? Options { get; init; }

    /// <summary>Registers extra services before the host is built.</summary>
    public Action<IServiceCollection>? Services { get; init; }

    /// <summary>Maps extra routes on the <c>/v1</c> group.</summary>
    public Action<RouteGroupBuilder>? Routes { get; init; }
}
