using Larasharp.App.Providers;
using Larasharp.Framework.Authorization;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Events;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Notifications;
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
            services.AddSingleton<Func<IServiceProvider, Func<Task>, Task>>(BindAsync);
            registry.Register(services, new ConfigurationServiceProvider(options),
                new DatabaseServiceProvider(options), new RedisServiceProvider(options),
                new TelemetryServiceProvider(), new LoggingServiceProvider(),
                new CacheServiceProvider(), new FilesystemServiceProvider(),
                new QueueServiceProvider(), new EventServiceProvider(), new MailServiceProvider(),
                new NotificationServiceProvider(), new SchedulingServiceProvider(),
                new AuthorizationServiceProvider());
        }
        registry.Register(services, additional);
        registry.Register(services, Discovery.Create<IServiceProviderModule>(typeof(AppServiceProvider).Assembly));
        registry.Attach(services);
    }

    internal static Task BindAsync(IServiceProvider provider, Func<Task> action) =>
        ServiceScope.RunAsync(new NamedServices<CacheStore, QueueManager, StorageDisk, IMailTransport,
            Notifier, IEventDispatcher>(
                provider.GetRequiredService<Larasharp.Framework.Support.Clock>(), provider.GetRequiredService<Log>(),
                provider.GetRequiredService<CacheStore>(), provider.GetRequiredService<QueueManager>(),
                provider.GetRequiredService<StorageDisk>(), provider.GetRequiredService<IMailTransport>(),
                provider.GetRequiredService<Notifier>(), provider.GetRequiredService<IEventDispatcher>(),
                provider.GetRequiredService<ApplicationOptions>()), action);
}
