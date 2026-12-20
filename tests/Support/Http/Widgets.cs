using Larasharp.Framework.Http;
using Larasharp.Framework.OpenApi;
using Larasharp.Framework.Http.Routing;
using Larasharp.Framework.Validation;
using System.Threading.Channels;

namespace Larasharp.Tests.Support.Http;

/// <summary>Registers the test-only <c>/v1/test-*</c> routes. They exist only in the test host.</summary>
internal static class Widgets
{
    public static ApplicationBuilderOptions Setup(Action<HttpOptions>? options = null, Action<IServiceCollection>? services = null) => new()
    {
        OpenApi = TestRoutes.Settings,
        Options = options,
        Services = collection =>
        {
            TestRoutes.Controllers(typeof(WidgetsController), typeof(HealthController), typeof(DocumentController))(collection);
            collection.AddSingleton(provider => new Lazy<Task<string>>(() => PublishedContract.PublishAsync(provider)));
            collection.AddSingleton(new WidgetStore());
            collection.AddSingleton(Channel.CreateUnbounded<ScopeProbe>());
            collection.AddScoped(provider => new ScopeProbe(provider.GetRequiredService<Channel<ScopeProbe>>()));
            collection.AddRequestValidator(new CreateWidgetValidator());
            collection.AddRequestValidator(new WidgetPartValidator());
            collection.AddRequestValidator(new UpdateWidgetValidator());
            collection.AddRequestValidator(new ChargeValidator());
            services?.Invoke(collection);
        },
    };
}
