using Larasharp.Framework.OpenApi;
using Larasharp.Framework.Http;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using System.Reflection;

namespace Larasharp.Tests.Support.Http;

internal static class TestRoutes
{
    internal const string Document = "/test-document.json";
    internal static OpenApiSettings Settings { get; } = new("fixtures", "test");

    internal static Action<IServiceCollection> Controllers(params Type[] controllers) => services =>
    {
        services.AddTransient(provider => new HealthController(provider.GetRequiredService<IOptions<HttpOptions>>()));
        services.AddTransient(provider => new DownloadController(provider.GetRequiredService<FilesystemManager>(), provider.GetRequiredService<ApplicationOptions>()));
        services.AddTransient(provider => new WidgetsController(provider.GetRequiredService<WidgetStore>()));
        services.AddTransient(provider => new DocumentController(provider.GetRequiredService<Lazy<Task<string>>>()));
        services.AddTransient(provider => new SlowController(provider.GetRequiredService<Func<Task>>()));
        services.AddTransient(_ => new FailureController());
        services.AddTransient(_ => new UnknownLimiterController());
        services.AddTransient(_ => new UnvalidatedController());
        services.AddTransient(_ => new OffsetItemsController());
        services.AddControllers().ConfigureApplicationPartManager(manager =>
        {
            manager.ApplicationParts.Clear();
            manager.ApplicationParts.Add(new FixturePart(controllers));
        }).AddControllersAsServices();
    };

    private sealed class FixturePart(Type[] controllers) : ApplicationPart, IApplicationPartTypeProvider
    {
        public override string Name => "Fixtures";
        public IEnumerable<TypeInfo> Types => controllers.Select(controller => controller.GetTypeInfo());
    }
}
