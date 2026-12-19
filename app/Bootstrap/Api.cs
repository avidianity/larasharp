using Larasharp.Platform.Http.Bootstrap;
using Larasharp.Host.Providers;
using Larasharp.Host.Routes.Http;
using Larasharp.Platform.Http;
using Larasharp.Platform.Http.Routing;

namespace Larasharp.Host.Bootstrap;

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
        return app.UseHttpFramework(v1 =>
        {
            ApiRoutes.MapVersioned(v1);
            setup.Routes?.Invoke(v1);
        }, root is null ? null : RuntimeSetup.Map, root is null ? null : JobServices.BindAsync);
    }
}
