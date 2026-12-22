using Larasharp.Framework.Http.Bootstrap;
using Larasharp.App.Config;
using Larasharp.App.Routes;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Http;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Logging;
using Larasharp.Framework.OpenApi;
using Larasharp.Framework.Validation;

namespace Larasharp.App.Bootstrap;

internal static class Application
{
    public static WebApplication CreateContract() => Build([], new ApplicationBuilderOptions(), null, includeDocument: true);

    public static WebApplication Create(string[] args) => Create(args, new ApplicationBuilderOptions());

    public static WebApplication Create(string[] args, ApplicationBuilderOptions setup) =>
        Build(args, setup, null, includeDocument: true);

    public static WebApplication Create(string[] args, string root) =>
        Create(args, new ApplicationBuilderOptions { Middleware = Middleware.Register }, root);

    public static WebApplication Create(string[] args, ApplicationBuilderOptions setup, string root) =>
        Build(args, setup, root, includeDocument: (setup.OpenApi ?? OpenApiConfig.Document).RegisterInHttpHost);

    private static WebApplication Build(string[] args, ApplicationBuilderOptions setup, string? root, bool includeDocument)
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
        var document = setup.OpenApi ?? OpenApiConfig.Document;
        List<IServiceProviderModule> providers =
        [
            new ValidationServiceProvider(assembly),
            new HttpServiceProvider(setup.Options),
            new ConsoleServiceProvider(assembly),
        ];
        if (includeDocument)
            providers.Add(new OpenApiServiceProvider(document));
        Providers.Register(services, configuration, providers);
        services.AddSingleton<Action<ExceptionConfiguration>>(Exceptions.Configure);
        if (setup.Exceptions is not null)
            services.AddSingleton(setup.Exceptions);
        if (configuration is not null)
            services.Configure<HttpOptions>(http => AppConfig.ConfigureHttp(http, configuration));
        setup.Services?.Invoke(services);
        HttpServiceProvider.RegisterPreflight(services);
        var app = builder.Build();
        return app.UseHttpFramework(ApiRoutes.Map, setup.Middleware,
            root is null ? null : MapRuntime, root is null ? null : Providers.BindAsync);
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
