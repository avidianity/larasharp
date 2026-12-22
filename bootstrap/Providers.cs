using Larasharp.App.Providers;
using Larasharp.App.Routes;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authorization;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Context;
using Larasharp.Framework.Database;
using Larasharp.Framework.Encryption;
using Larasharp.Framework.Events;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Hashing;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Process;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Redis;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Telemetry;

namespace Larasharp.App.Bootstrap;

internal static class Providers
{
    internal static void Register(IServiceCollection services, ApplicationOptions? options,
        IEnumerable<IServiceProviderModule> additional)
    {
        var registry = new ProviderRegistry();
        registry.Register(services, new FoundationServiceProvider());
        if (options is not null)
        {
            services.AddSingleton(JobDiscovery.Discover(typeof(AppServiceProvider).Assembly));
            services.AddScoped<ApplicationServices>();
            services.AddSingleton<Func<IServiceProvider, Func<Task>, Task>>(BindAsync);
            registry.Register(services, new ConfigurationServiceProvider(options),
                new ContextServiceProvider(),
                new EncryptionServiceProvider(),
                new DatabaseServiceProvider(options), new RedisServiceProvider(options),
                new BootstrapServiceProvider(options),
                new TelemetryServiceProvider(), new LoggingServiceProvider(),
                new CacheServiceProvider(), new FilesystemServiceProvider(),
                new QueueServiceProvider(), new EventServiceProvider(), new BroadcastingServiceProvider(Channels.Register),
                new MailServiceProvider(),
                new NotificationServiceProvider(), new SchedulingServiceProvider(),
                new AuthenticationServiceProvider(), new AuthorizationServiceProvider(), new HashingServiceProvider(),
                new ProcessServiceProvider());
        }
        registry.Register(services, additional);
        var application = Discovery.Create<IServiceProviderModule>(typeof(AppServiceProvider).Assembly).ToArray();
        registry.Register(services, application.Where(provider => provider is not IModule));
        var modules = application.OfType<IModule>().ToArray();
        registry.Register(services, modules);
        registry.Attach(services);
    }

    internal static Task BindAsync(IServiceProvider provider, Func<Task> action) =>
        ServiceScope.RunAsync(provider.GetRequiredService<ApplicationServices>(), action);
}
