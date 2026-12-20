using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Http.Routing;
using Larasharp.Framework.Validation;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Diagnostics;

namespace Larasharp.Framework.Http.Bootstrap;

/// <summary>Registers the HTTP framework and builds its middleware pipeline in the documented order.</summary>
public static class HttpKernel
{
    /// <summary>The URL prefix of the first API version.</summary>
    public const string V1Prefix = "/v1";

    public static WebApplication UseHttpFramework(this WebApplication app, Action<WebApplication> routes,
        ApplicationBuilderOptions setup, Action<WebApplication>? configure = null,
        Func<IServiceProvider, Func<Task>, Task>? bind = null)
    {
        ArgumentNullException.ThrowIfNull(setup);
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(routes);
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
        app.UseMiddleware<ThrottleMiddleware>();
        if (bind is not null)
            app.Use((context, next) => bind(context.RequestServices, () => next(context)));
        app.Use(IdempotencyMiddleware.InvokeAsync);
        routes(app);
        setup.RootRoutes?.Invoke(app);
        setup.Routes?.Invoke(app.MapGroup(V1Prefix).ValidateRequests());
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
