using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Notifications;

/// <summary>Fluent builder for on-demand anonymous notifications analogous to Laravel's <c>Notification::route(...)</c>.</summary>
public sealed class OnDemandNotification
{
    private readonly INotifier notifier;
    private readonly Dictionary<string, string> routes = new(StringComparer.Ordinal);
    private string timeZone = "UTC";

    internal OnDemandNotification(INotifier notifier, string channel, string address)
    {
        this.notifier = notifier ?? throw new ArgumentNullException(nameof(notifier));
        Route(channel, address);
    }

    /// <summary>Adds or overrides the delivery route for <paramref name="channel"/>.</summary>
    public OnDemandNotification Route(string channel, string address)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        routes[channel] = address;
        return this;
    }

    /// <summary>Sets the IANA time zone used when rendering dates for this anonymous recipient.</summary>
    public OnDemandNotification TimeZone(string timeZoneId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(timeZoneId);
        timeZone = timeZoneId;
        return this;
    }

    /// <summary>Builds the anonymous <see cref="Recipient"/> carrying all configured channel routes.</summary>
    public Recipient BuildRecipient() => new(Recipient.AnonymousId)
    {
        Email = routes.GetValueOrDefault(Notification.Mail),
        Phone = routes.GetValueOrDefault(Notification.Text),
        TimeZone = timeZone,
        Routes = new Dictionary<string, string>(routes, StringComparer.Ordinal),
    };

    /// <summary>Queues <paramref name="notification"/> for the configured on-demand routes.</summary>
    public Task SendAsync(Notification notification, CancellationToken cancellationToken = default) =>
        notifier.SendAsync(BuildRecipient(), notification, cancellationToken);

    /// <summary>Queues <paramref name="notification"/> with explicit base dispatch options.</summary>
    public Task SendAsync(Notification notification, DispatchOptions defaults, CancellationToken cancellationToken = default) =>
        notifier.SendAsync(BuildRecipient(), notification, defaults, cancellationToken);

    /// <summary>Delivers <paramref name="notification"/> immediately inline without queueing.</summary>
    public Task SendNowAsync(Notification notification, CancellationToken cancellationToken = default) =>
        notifier.SendNowAsync(BuildRecipient(), notification, cancellationToken);
}
