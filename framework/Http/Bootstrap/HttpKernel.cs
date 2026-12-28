using Larasharp.Framework.Foundation;
using Larasharp.Framework.Http.ContentNegotiation;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.Middleware;
using Microsoft.Extensions.Options;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Http.Bootstrap;

/// <summary>Builds the HTTP pipeline and delegates controller mapping to the application.</summary>
public static class HttpKernel
{
    public static WebApplication UseHttpFramework(this WebApplication app, Action<WebApplication> routes,
        Action<IApplicationBuilder>? middleware = null, Action<WebApplication>? configure = null,
        Func<IServiceProvider, Func<Task>, Task>? bind = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(routes);
        var renderer = app.Services.GetRequiredService<ErrorRenderer>();
        if (app.Services.GetRequiredService<IOptions<HttpOptions>>().Value.ForwardedHeaders is { } configureForwarded)
        {
            var forwardedOptions = new ForwardedHeadersOptions();
            configureForwarded(forwardedOptions);
            app.UseForwardedHeaders(forwardedOptions);
        }

        app.UseMiddleware<RequestContext>();
        app.UseLarasharpContext();
        configure?.Invoke(app);
        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            ExceptionHandler = static _ => Task.CompletedTask,
            SuppressDiagnosticsCallback = static _ => true,
        });
        app.UseStatusCodePages(context => renderer.WriteStatusAsync(context.HttpContext));
        app.UseMiddleware<NegotiationMiddleware>();
        app.UseMiddleware<MaintenanceModeMiddleware>();
        app.UseRouting();
        middleware?.Invoke(app);
        app.Services.GetService<ScopePipeline>()?.CloseMiddleware(app);
        app.UseMiddleware<ThrottleMiddleware>();
        if (bind is not null)
            app.Use((context, next) => bind(context.RequestServices, () => next(context)));
        app.Use(IdempotencyMiddleware.InvokeAsync);
        routes(app);
        app.UseEndpoints(static _ => { });
        app.Services.GetRequiredService<Preflight>().Routes = app;
        return app;
    }

    /// <summary>Applies the API's JSON rules: snake_case names, strict numbers and no unknown fields.</summary>
    public static void Json(JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!JsonSerializer.IsReflectionEnabledByDefault)
            options.TypeInfoResolverChain.Add(ErrorJson.Default);
        options.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
        options.DictionaryKeyPolicy = null;
        options.NumberHandling = JsonNumberHandling.Strict;
        options.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false));
    }
}
