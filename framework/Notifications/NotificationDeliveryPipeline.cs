using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Notifications.Channels;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Notifications;

internal static class NotificationDeliveryPipeline
{
    public static string[] ValidateAndResolveChannels(Recipient recipient, Notification notification)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        ArgumentException.ThrowIfNullOrWhiteSpace(recipient.Type, nameof(recipient));
        ArgumentException.ThrowIfNullOrWhiteSpace(recipient.Id, nameof(recipient));
        ArgumentException.ThrowIfNullOrWhiteSpace(recipient.TimeZone, nameof(recipient));
        _ = TimeZoneInfo.FindSystemTimeZoneById(recipient.TimeZone);
        var via = notification.Via(recipient)
            ?? throw new InvalidOperationException($"{notification.GetType().Name}.Via returned null.");
        var channels = new List<string>(via.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var channel in via)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(channel, nameof(notification));
            if (seen.Add(channel))
                channels.Add(channel);
        }
        return [.. channels];
    }

    public static Task DeliverAsync(
        IPackageJobs runtime,
        IServiceProvider? services,
        Recipient recipient,
        Notification notification,
        string channel,
        CancellationToken cancellationToken,
        Ulid? notificationId = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return NotificationTelemetry.DispatchAsync(
            notification.GetType().Name,
            channel,
            () => DeliverChannelAsync(runtime, services, recipient, notification, channel, notificationId, cancellationToken));
    }

    private static async Task<bool> DeliverChannelAsync(
        IPackageJobs runtime,
        IServiceProvider? services,
        Recipient recipient,
        Notification notification,
        string channel,
        Ulid? notificationId,
        CancellationToken cancellationToken)
    {
        if (!await IsEligibleAsync(services, recipient, notification, channel, cancellationToken).ConfigureAwait(false))
            return false;
        var events = services?.GetService<IEventDispatcher>();
        if (events is not null)
        {
            var sending = new NotificationSending(recipient, notification, channel);
            await events.DispatchAsync(sending, cancellationToken).ConfigureAwait(false);
            if (sending.Cancelled)
                return false;
        }
        var format = new NotificationFormat(TimeZoneInfo.FindSystemTimeZoneById(recipient.TimeZone));
        var transport = services?.GetService<INotificationTransport>()
            ?? (INotificationTransport)runtime.Create(typeof(INotificationTransport));
        var renderer = ResolveChannel(services ?? runtime.Services, channel);
        var delivery = Render(renderer, notification, recipient, format, channel, notificationId);
        if (delivery is null)
            return false;
        if (!await NotificationTransports.TrySendAsync(transport, delivery, cancellationToken).ConfigureAwait(false))
            return false;
        if (events is not null)
            await events.DispatchAsync(new NotificationSent(recipient, notification, channel, delivery), cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static async Task<bool> IsEligibleAsync(
        IServiceProvider? services,
        Recipient recipient,
        Notification notification,
        string channel,
        CancellationToken cancellationToken)
    {
        if (!await notification.ShouldSendAsync(recipient, channel, cancellationToken).ConfigureAwait(false))
            return false;
        var eligibility = services?.GetService<INotificationEligibility>();
        return eligibility is null
            || await eligibility.ShouldSendAsync(recipient, notification, channel, cancellationToken).ConfigureAwait(false);
    }

    // Built-in channels skip recipients without a route instead of failing the remaining deliveries.
    private static Delivery? Render(
        INotificationChannel renderer, Notification notification, Recipient recipient, NotificationFormat format, string channel, Ulid? notificationId)
    {
        var delivery = renderer is NotificationChannel builtIn
            ? builtIn.TryRender(notification, recipient, format)
            : renderer.Render(notification, recipient, format);
        return delivery is not null && channel == Notification.Database && notificationId is { } id && delivery.Id is null
            ? delivery with { Id = id }
            : delivery;
    }

    private static INotificationChannel ResolveChannel(IServiceProvider? services, string channel)
    {
        if (services is IKeyedServiceProvider && services.GetKeyedService<INotificationChannel>(channel) is { } resolved)
            return resolved;

        // Standalone queues may supply only an INotificationTransport.
        return channel switch
        {
            Notification.Mail => NotificationChannel.Mail,
            Notification.Text => NotificationChannel.Text,
            Notification.Database => NotificationChannel.Database,
            _ => throw new NotSupportedException($"Unknown notification channel {channel}."),
        };
    }
}
