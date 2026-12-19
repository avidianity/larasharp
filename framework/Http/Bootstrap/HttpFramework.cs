using Larasharp.Platform.Http.Exceptions;
using Larasharp.Platform.Http.Middleware;
using Larasharp.Platform.Http.Routing;
using Larasharp.Platform.OpenApi;
using Larasharp.Platform.Validation;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;

namespace Larasharp.Platform.Http.Bootstrap;

/// <summary>Registers the HTTP framework and builds its middleware pipeline in the documented order.</summary>
internal static class HttpFramework
{
    /// <summary>The URL prefix of the first API version.</summary>
    public const string V1Prefix = "/v1";

    public static WebApplicationBuilder AddHttpFramework(this WebApplicationBuilder builder, Action<HttpOptions>? configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var messages = Messages.Load(AppContext.BaseDirectory);
        ValidationSetup.Apply(messages);
        services.AddOptions<HttpOptions>().Configure(options => configure?.Invoke(options));
        services.AddSingleton(messages);
        services.AddSingleton<TimeProvider, Larasharp.Platform.Support.Clock>();
        services.ConfigureHttpJsonOptions(options => Json(options.SerializerOptions));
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
        services.AddSingleton<Throttling>();
        services.AddSingleton<IdempotencyStore>();
        services.AddHealthChecks();
        services.AddHostedService<Preflight>();
        services.AddContract();
        return builder;
    }

    /// <summary>
    /// Builds the pipeline and maps the routes. <paramref name="v1"/> maps onto the <c>/v1</c> group, which validates every input.
    /// Endpoints are registered before the host starts, so the contract and startup checks see every route.
    /// </summary>
    public static WebApplication UseHttpFramework(this WebApplication app, Action<RouteGroupBuilder> v1,
        Action<WebApplication>? configure = null, Func<IServiceProvider, Func<Task>, Task>? bind = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(v1);
        var renderer = app.Services.GetRequiredService<ErrorRenderer>();
        app.UseMiddleware<RequestContext>();
        configure?.Invoke(app);
        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            ExceptionHandler = static _ => Task.CompletedTask,
            SuppressDiagnosticsCallback = static _ => true,
        });
        app.UseStatusCodePages(context => renderer.WriteStatusAsync(context.HttpContext));
        app.UseRouting();
        app.UseMiddleware<Throttling>();
        if (bind is not null)
            app.Use((context, next) => bind(context.RequestServices, () => next(context)));
        app.Use(Idempotency.BufferAsync);
        HealthEndpoints.Map(app);
        ContractEndpoint.Map(app);
        v1(app.MapGroup(V1Prefix).ValidateRequests());
        app.UseEndpoints(static _ => { });
        return app;
    }

    /// <summary>Applies the API's JSON rules: snake_case names, strict numbers and no unknown fields.</summary>
    public static void Json(JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
        options.DictionaryKeyPolicy = null;
        options.NumberHandling = JsonNumberHandling.Strict;
        options.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false));
    }
}
