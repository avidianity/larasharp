using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Controllers;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Validation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.Http.Bootstrap;

public sealed class HttpServiceProvider(Action<HttpOptions>? configure) : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        services.AddOptions<HttpOptions>().Configure(options => configure?.Invoke(options));
        services.ConfigureHttpJsonOptions(options => HttpKernel.Json(options.SerializerOptions));
        services.AddControllers()
            .ConfigureApplicationPartManager(manager =>
            {
                var defaults = manager.FeatureProviders.Single(provider => provider.GetType() == typeof(ControllerFeatureProvider));
                manager.FeatureProviders.Remove(defaults);
                manager.FeatureProviders.Add(new InternalControllerFeatureProvider());
            })
            .AddJsonOptions(options =>
            {
                HttpKernel.Json(options.JsonSerializerOptions);
                options.AllowInputFormatterExceptionMessages = false;
            })
            .ConfigureApiBehaviorOptions(options =>
            {
                options.InvalidModelStateResponseFactory = ControllerValidation.Invalid;
                options.SuppressMapClientErrors = true;
            });
        services.AddOptions<MvcOptions>().Configure<IServiceProvider>((options, provider) =>
        {
            options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
            options.Conventions.Add(new ControllerValidation(provider));
        });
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
