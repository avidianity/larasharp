using Larasharp.Host.Http;

namespace Larasharp.Host;

internal static class Api
{
    public static WebApplication Create(string[] args) => Create(args, new ApiSetup());

    public static WebApplication Create(string[] args, string root) => Create(args, new ApiSetup(), root);

    public static WebApplication Create(string[] args, ApiSetup setup, string? root = null)
    {
        ArgumentNullException.ThrowIfNull(setup);
        var configuration = root is null ? null : EnvironmentFile.Load(root);
        var options = new WebApplicationOptions
        {
            Args = args,
            ApplicationName = typeof(Api).Assembly.GetName().Name,
            EnvironmentName = configuration?.App.Environment,
        };
        var builder = WebApplication.CreateBuilder(options).AddHttpFramework(setup.Options);
        setup.Services?.Invoke(builder.Services);
        if (root is not null)
        {
            RuntimeSetup.Configure(builder, root, configuration!);
            builder.Services.Configure<HttpOptions>(http => http.RateLimits[RateLimitDefaults.Api] = configuration!.RateLimits.PerMinute);
        }
        var app = builder.Build();
        if (root is not null)
            RuntimeSetup.Map(app);
        return app.UseHttpFramework(v1 =>
        {
            MapRoutes(v1);
            setup.Routes?.Invoke(v1);
        });
    }

    /// <summary>Maps the application's versioned routes. Each module adds its own group here.</summary>
    private static void MapRoutes(RouteGroupBuilder v1) => ArgumentNullException.ThrowIfNull(v1);
}
