using Larasharp.Framework.Authorization;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Client;
using Larasharp.Framework.Http.ContentNegotiation;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Controllers;
using Larasharp.Framework.Http.Cookies;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Http.RateLimiting;
using Larasharp.Framework.Http.Routing;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.Http.Bootstrap;

public sealed class HttpServiceProvider(Action<HttpOptions>? configure) : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        RegisterSettings(services);
        services.AddTelemetrySource(ErrorReporter.MeterName);
        new AuthorizationServiceProvider().Register(services);
        services.AddAuthorization();
        services.AddOptions<HttpOptions>().Configure<IServiceProvider>((options, provider) =>
        {
            if (provider.GetService<RateLimitOptions>()?.PerMinute is { } perMinute)
                options.RateLimits[HttpOptions.DefaultLimiter] = perMinute;
            configure?.Invoke(options);
        });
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
                options.SuppressMapClientErrors = true;
            });
        services.AddOptions<MvcOptions>().Configure<IOptions<JsonOptions>>((options, json) =>
        {
            options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
            options.InputFormatters.Add(new ToonInputFormatter(json.Value.JsonSerializerOptions));
            options.OutputFormatters.Add(new ToonOutputFormatter(json.Value.JsonSerializerOptions));
        });
        services.AddOptions<KestrelServerOptions>().Configure<IOptions<HttpOptions>>((kestrel, http) =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = http.Value.MaxRequestBodyBytes;
        });
        services.AddOptions<HostOptions>().Configure<IOptions<HttpOptions>>((host, http) => host.ShutdownTimeout = http.Value.ShutdownTimeout);
        services.TryAddSingleton<ExceptionConfiguration>();
        services.TryAddSingleton<IApplicationExceptionHandler, ExceptionHandler>();
        services.AddSingleton<ErrorReporter>();
        services.AddSingleton<IExceptionReportSink, HttpErrorReportSink>();
        services.AddSingleton<ErrorRenderer>();
        services.AddSingleton<IExceptionHandler>(provider => provider.GetRequiredService<ErrorRenderer>());
        services.TryAddSingleton<RequestLimiter>();
        services.AddSingleton<ThrottleMiddleware>();
        services.AddSingleton<NegotiationMiddleware>();
        services.AddSingleton<MaintenanceModeMiddleware>();
        services.AddSingleton<IdempotencyStore>();
        services.AddOptions<SignedUrlOptions>();
        services.TryAddSingleton<ISignedUrlGenerator>(provider => new SignedUrlGenerator(
            provider.GetRequiredService<IOptions<SignedUrlOptions>>(),
            provider.GetService<TimeProvider>(),
            provider.ResolveStore(),
            provider.GetService<IIsolationScope>()));
        services.AddOptions<CookieEncryptionOptions>();
        services.TryAddScoped<CookieScopeCapture>();
        services.TryAddScoped<ICookieJar>(provider =>
        {
            var cookies = provider.GetService<CookieDefaultsOptions>();
            var environment = CookieDefaultsOptions.ResolveEnvironment(provider);
            return new CookieJar(
                cookies?.ForEnvironment(environment),
                provider.GetService<TimeProvider>(),
                requireMiddleware: true);
        });
        services.AddHttpClient();
        services.AddSingleton<IHttpClient, LarasharpHttpClient>();
        services.AddHealthChecks();
        services.PostConfigure<Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckServiceOptions>(LiveHealthCheck.Wrap);
    }

    /// <summary>Registers HTTP settings without adding ASP.NET Core host services, so console commands and workers check them too.</summary>
    public static void RegisterSettings(IServiceCollection services, bool requiresLimit = true)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<ServerCheck>(CheckServers);
        services.AddSettings<CookieDefaultsOptions>(static _ => { });
        if (requiresLimit || (services.IncludesSettings<RateLimitOptions>() && services.Settings<RateLimitOptions>().PerMinute is not null))
            services.AddSettings<RateLimitOptions>(static _ => { });
    }

    public static void RegisterPreflight(IServiceCollection services) =>
        services.AddSingleton<Preflight>().AddHostedService(provider => provider.GetRequiredService<Preflight>());

    private static void CheckServers(IServiceProvider services, ServerIssues issues)
    {
        issues.Check("RATE_LIMIT_PER_MINUTE", services.GetService<IThrottleStore>() ?? services.GetService<RequestLimiter>()?.Store);
        issues.Check("HTTP_IDEMPOTENCY", services.GetService<IIdempotencyClaimStore>() ?? services.GetService<IdempotencyStore>()?.Store);
    }
}
