using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Bootstrap;
using Larasharp.Framework.Logging;
using Larasharp.Framework.OpenApi;
using Larasharp.Framework.Validation;

namespace Larasharp.Framework.Bootstrap;

/// <summary>Builds configured ASP.NET Core hosts from an <see cref="ApplicationDefinition"/>.</summary>
public static class ApplicationHost
{
    public static WebApplication CreateContract(ApplicationDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return Build(definition, [], new ApplicationBuilderOptions(), null, includeDocument: true);
    }

    public static WebApplication Create(
        ApplicationDefinition definition,
        string[] args,
        ApplicationBuilderOptions? setup = null,
        string? root = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(args);
        var resolvedSetup = (setup ?? new ApplicationBuilderOptions()) with
        {
            Middleware = ComposeMiddleware(definition, setup, root),
        };
        var includeDocument = root is null || (resolvedSetup.OpenApi ?? definition.OpenApi).RegisterInHttpHost;
        return Build(definition, args, resolvedSetup, root, includeDocument);
    }

    private static Action<IApplicationBuilder>? ComposeMiddleware(
        ApplicationDefinition definition,
        ApplicationBuilderOptions? setup,
        string? root)
    {
        var appMiddleware = root is null ? null : definition.ConfigureMiddleware;
        var extraMiddleware = setup?.Middleware;
        if (appMiddleware is null)
            return extraMiddleware;
        if (extraMiddleware is null)
            return appMiddleware;
        return pipeline =>
        {
            extraMiddleware(pipeline);
            appMiddleware(pipeline);
        };
    }

    private static WebApplication Build(
        ApplicationDefinition definition,
        string[] args,
        ApplicationBuilderOptions setup,
        string? root,
        bool includeDocument)
    {
        var configuration = root is null ? null : definition.LoadConfiguration(root);
        var assembly = definition.ApplicationAssembly;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = root,
            ApplicationName = assembly.GetName().Name,
            EnvironmentName = configuration?.App.Environment,
        });
        var services = builder.Services;
        var document = setup.OpenApi ?? definition.OpenApi;
        List<IServiceProviderModule> providers =
        [
            new ValidationServiceProvider(assembly),
            new HttpServiceProvider(setup.Options),
            definition.CreateCommands(),
        ];
        if (includeDocument)
            providers.Add(new OpenApiServiceProvider(document));
        FrameworkProviders.Register(services, configuration, definition, providers);
        if (definition.ConfigureExceptions is not null)
            services.AddSingleton(definition.ConfigureExceptions);
        if (setup.Exceptions is not null)
            services.AddSingleton(setup.Exceptions);
        if (configuration is not null)
            services.Configure<HttpOptions>(http => ConfigureHttp(http, configuration, definition));
        else
            builder.Host.UseDefaultServiceProvider(SkipUnusedServices);
        setup.Services?.Invoke(services);
        ProviderRegistry.FinishRegistration(services);
        HttpServiceProvider.RegisterPreflight(services);
        var app = builder.Build();
        var mapRoutes = definition.MapApiRoutes ?? (static web => web.MapControllers());
        return app.UseHttpFramework(mapRoutes, setup.Middleware,
            root is null ? null : MapRuntime, root is null ? null : FrameworkProviders.BindAsync);
    }

    /// <summary>Without configuration the host only reads the routes, so services that need a database or a queue cannot be built.</summary>
    private static void SkipUnusedServices(HostBuilderContext context, ServiceProviderOptions options)
    {
        options.ValidateOnBuild = false;
        options.ValidateScopes = context.HostingEnvironment.IsDevelopment();
    }

    private static void ConfigureHttp(HttpOptions http, ApplicationOptions settings, ApplicationDefinition definition)
    {
        http.RateLimits[HttpOptions.DefaultLimiter] = settings.RateLimits.PerMinute;
        definition.ConfigureHttp?.Invoke(http, settings);
    }

    private static void MapRuntime(WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            await next(context).ConfigureAwait(false);
            var log = context.RequestServices.GetRequiredService<Log>();
            log.WithStatus(context.Response.StatusCode);
            await log.WriteAsync(Severity.Info, "http.completed").ConfigureAwait(false);
        });
    }
}
