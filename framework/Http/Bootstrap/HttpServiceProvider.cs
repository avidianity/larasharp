using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.Middleware;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.Http.Bootstrap;

public sealed class HttpServiceProvider(Action<HttpOptions>? configure) : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        services.AddOptions<HttpOptions>().Configure(options => configure?.Invoke(options));
        services.ConfigureHttpJsonOptions(options => HttpKernel.Json(options.SerializerOptions));
        services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
        services.AddOptions<KestrelServerOptions>().Configure<IOptions<HttpOptions>>((kestrel, http) =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = http.Value.MaxRequestBodyBytes;
        });
        services.AddOptions<HostOptions>().Configure<IOptions<HttpOptions>>((host, http) => host.ShutdownTimeout = http.Value.ShutdownTimeout);
        services.AddSingleton<ErrorReporter>();
        services.AddSingleton<ErrorRenderer>();
        services.AddSingleton<IExceptionHandler>(provider => provider.GetRequiredService<ErrorRenderer>());
        services.AddSingleton<ThrottleMiddleware>();
        services.AddSingleton<IdempotencyStore>();
        services.AddHealthChecks();
    }

    public static void RegisterPreflight(IServiceCollection services) => services.AddHostedService<Preflight>();
}
