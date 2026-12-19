using Larasharp.App.Config;
using Larasharp.App.Http.Endpoints;
using Larasharp.App.Routes;
using Larasharp.Framework.Config;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Bootstrap;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Http.Routing;
using Larasharp.Framework.Logging;
using Larasharp.Framework.OpenApi;
using Larasharp.Framework.Validation;

namespace Larasharp.App.Bootstrap;

internal static class Application
{
    public static WebApplication Create(string[] args) => Create(args, new ApplicationBuilderOptions());

    public static WebApplication Create(string[] args, string root) => Create(args, new ApplicationBuilderOptions(), root);

    public static WebApplication Create(string[] args, ApplicationBuilderOptions setup, string? root = null)
    {
        ArgumentNullException.ThrowIfNull(setup);
        var configuration = root is null ? null : EnvironmentFile.Load(root);
        var assembly = typeof(Application).Assembly;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = root,
            ApplicationName = assembly.GetName().Name,
            EnvironmentName = configuration?.App.Environment,
        });
        var services = builder.Services;
        Providers.Register(services, configuration,
            [new ValidationServiceProvider(), new HttpServiceProvider(setup.Options), new OpenApiServiceProvider()]);
        var modules = Discovery.Create<IModule>(assembly).ToArray();
        var endpoints = Discovery.Create<IEndpoint>(assembly).ToArray();
        foreach (var module in modules)
            module.Register(services);
        foreach (var endpoint in endpoints)
            endpoint.Register(services);
        if (configuration is not null)
            services.Configure<HttpOptions>(http => AppConfig.ConfigureHttp(http, configuration));
        setup.Services?.Invoke(services);
        services.AddHostedService<Preflight>();
        var app = builder.Build();
        return app.UseHttpFramework(v1 =>
        {
            ApiRoutes.Map(v1, modules, endpoints);
            setup.Routes?.Invoke(v1);
        }, root is null ? null : MapRuntime, root is null ? null : Providers.BindAsync);
    }

    private static void MapRuntime(WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            await next(context).ConfigureAwait(false);
            var log = context.RequestServices.GetRequiredService<Log>();
            log.WithContext("status", context.Response.StatusCode);
            await log.WriteAsync(Severity.Info, "http.completed").ConfigureAwait(false);
        });
        SignedDownloadRoutes.Map(app);
    }
}
