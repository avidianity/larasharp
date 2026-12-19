using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Queue;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Notifications;

/// <summary>Registers notification channels, their transport and the scoped dispatcher.</summary>
public sealed class NotificationServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        services.TryAddKeyedSingleton<INotificationChannel>(Notification.Mail, NotificationChannel.Mail);
        services.TryAddKeyedSingleton<INotificationChannel>(Notification.Text, NotificationChannel.Text);
        services.TryAddSingleton(provider => NotificationTransports.Create(
            provider.GetRequiredService<ApplicationOptions>().Mail.Mailer,
            provider.GetRequiredService<ILogger<Notifier>>(),
            provider.GetRequiredService<IMailTransport>()));
        services.AddScoped(provider => new Notifier(provider.GetRequiredService<QueueManager>(), new DispatchOptions()));
    }
}
