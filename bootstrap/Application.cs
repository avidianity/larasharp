using Larasharp.App.Config;
using Larasharp.App.Routes;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Foundation;

namespace Larasharp.App.Bootstrap;

internal static class Application
{
    private static readonly ApplicationDefinition Instance = Build();

    internal static ApplicationDefinition Configure() => Instance;

    private static ApplicationDefinition Build() =>
        ApplicationDefinition.Create(typeof(Application).Assembly)
            .WithPackages(Packages.All)
            .WithProviders(Providers.All)
            .WithConfig(config =>
            {
                AppConfig.Configure(config);
                AuthConfig.Configure(config);
                CacheConfig.Configure(config);
                CookiesConfig.Configure(config);
                DatabaseConfig.Configure(config);
                FilesystemsConfig.Configure(config);
                HttpConfig.Configure(config);
                LoggingConfig.Configure(config);
                MailConfig.Configure(config);
                QueueConfig.Configure(config);
            })
            .WithOpenApi(OpenApiConfig.Document)
            .WithRouting(
                api: ApiRoutes.Map,
                console: ConsoleRoutes.Register,
                channels: Channels.Register)
            .WithMiddleware(ConfigureMiddleware)
            .WithExceptions(ConfigureExceptions);

    internal static void ConfigureMiddleware(IApplicationBuilder pipeline)
    {
        // Register custom middleware with `pipeline.UseMiddleware<T>()`.
    }

    internal static void ConfigureExceptions(ExceptionConfiguration exceptions)
    {
        // Report exceptions with `exceptions.Report<TException>(...)`.
        // Customize responses with `exceptions.Render<TException>(...)`.
    }
}
