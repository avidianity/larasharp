using Larasharp.Framework.Foundation;
using Larasharp.Framework.Http;
using Larasharp.Framework.OpenApi;

namespace Larasharp.Framework.Bootstrap;

/// <summary>Host settings for services, middleware, exception handling, and contract generation.</summary>
public sealed record ApplicationBuilderOptions
{
    /// <summary>Changes the HTTP framework settings.</summary>
    public Action<HttpOptions>? Options { get; init; }

    /// <summary>Configures application exception reporting, mapping, and rendering.</summary>
    public Action<ExceptionConfiguration>? Exceptions { get; init; }

    /// <summary>Registers extra services before the host is built.</summary>
    public Action<IServiceCollection>? Services { get; init; }

    /// <summary>Registers application middleware after routing and before rate limiting.</summary>
    public Action<IApplicationBuilder>? Middleware { get; init; }

    public OpenApiSettings? OpenApi { get; init; }
}
