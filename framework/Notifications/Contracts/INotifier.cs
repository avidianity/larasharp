using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Notifications.Contracts;

/// <summary>Dispatches notifications either queued per channel or immediately inline.</summary>
public interface INotifier
{
    /// <summary>Queues a notification for each channel the notification picks.</summary>
    Task SendAsync(Recipient recipient, Notification notification, CancellationToken cancellationToken);

    /// <summary>Queues a notification for each channel using the supplied base dispatch options.</summary>
    Task SendAsync(Recipient recipient, Notification notification, DispatchOptions defaults, CancellationToken cancellationToken);

    /// <summary>Queues a notification for multiple recipients using default dispatch options.</summary>
    Task SendAsync(IEnumerable<Recipient> recipients, Notification notification, CancellationToken cancellationToken);

    /// <summary>Queues a notification for multiple recipients using the supplied base dispatch options.</summary>
    Task SendAsync(IEnumerable<Recipient> recipients, Notification notification, DispatchOptions defaults, CancellationToken cancellationToken);

    /// <summary>Delivers a notification immediately inline without queueing.</summary>
    Task SendNowAsync(Recipient recipient, Notification notification, CancellationToken cancellationToken);

    /// <summary>Delivers a notification immediately inline for multiple recipients without queueing.</summary>
    Task SendNowAsync(IEnumerable<Recipient> recipients, Notification notification, CancellationToken cancellationToken);
}
