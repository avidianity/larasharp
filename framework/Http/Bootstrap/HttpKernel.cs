using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Http.Routing;
using Larasharp.Framework.OpenApi;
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

    /// <summary>
    /// Builds the pipeline and maps the routes. <paramref name="v1"/> maps onto the <c>/v1</c> group, which validates every input.
    /// Endpoints are registered before the host starts, so the contract and startup checks see every route.
    /// </summary>
    public static WebApplication UseHttpFramework(this WebApplication app, Action<RouteGroupBuilder> v1,
        Action<WebApplication>? configure = null, Func<IServiceProvider, Func<Task>, Task>? bind = null, Action<WebApplication>? rootRoutes = null)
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
        app.UseMiddleware<ThrottleMiddleware>();
        if (bind is not null)
            app.Use((context, next) => bind(context.RequestServices, () => next(context)));
        app.Use(IdempotencyMiddleware.BufferAsync);
        if (rootRoutes is null)
        {
            HealthEndpoints.Map(app);
            ContractEndpoint.Map(app);
        }
        else
            rootRoutes(app);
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
