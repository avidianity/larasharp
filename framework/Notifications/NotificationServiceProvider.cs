using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Notifications.Channels;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Transports;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Notifications;

/// <summary>Registers notification channels, their transport and the scoped dispatcher.</summary>
public sealed class NotificationServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<ServerCheck>(CheckServers);
        services.AddTelemetrySource(NotificationTelemetry.SourceName);
        services.AddDriverSetting<INotificationTransport>("NOTIFICATION_TRANSPORT");
        services.AddSettings<NotificationSettings>();
        services.TryAddKeyedSingleton<INotificationChannel>(Notification.Mail, NotificationChannel.Mail);
        services.TryAddKeyedSingleton<INotificationChannel>(Notification.Text, NotificationChannel.Text);
        services.TryAddKeyedSingleton<INotificationChannel>(Notification.Database, NotificationChannel.Database);
        services.TryAddKeyedSingleton<INotificationTransport>("log", (provider, _) =>
            new LogTransport(
                provider.GetRequiredService<ILogger<Notifier>>(),
                provider.GetRequiredService<IMailTransport>(),
                provider.GetService<INotificationStore>(),
                provider.GetService<TimeProvider>()));
        services.TryAddKeyedSingleton<INotificationTransport>("array", (provider, _) =>
            new ArrayTransport(
                provider.GetRequiredService<IMailTransport>(),
                provider.GetService<INotificationStore>(),
                provider.GetService<TimeProvider>()));
        services.TryAddSingleton(static provider =>
        {
            var name = provider.GetRequiredService<NotificationSettings>().Transport;
            provider.CheckDriver<INotificationTransport>("NOTIFICATION_TRANSPORT", name);
            return provider.GetRequiredKeyedService<INotificationTransport>(name);
        });
        services.AddScoped(provider => new Notifier(provider.GetRequiredService<QueueManager>(), new DispatchOptions()));
        services.TryAddScoped<INotifier>(provider => provider.GetRequiredService<Notifier>());
    }

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = services.GetRequiredService<INotificationTransport>();
        return Task.CompletedTask;
    }

    private static void CheckServers(IServiceProvider services, ServerIssues issues)
    {
        issues.Check("NOTIFICATION_TRANSPORT", services.GetService<INotificationTransport>());
        issues.Check("INotificationStore", services.GetService<INotificationStore>());
    }
}
