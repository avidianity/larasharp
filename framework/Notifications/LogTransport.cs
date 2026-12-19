using Larasharp.Platform.Queue;

namespace Larasharp.Platform.Notifications;

/// <summary>The <c>log</c> driver and default: writes each message to the log and sends nothing.</summary>
/// <param name="logger">The log.</param>
public sealed class LogTransport(ILogger logger) : INotificationTransport
{
    /// <inheritdoc />
    public Task SendAsync(Delivery delivery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        JobsLog.Notification(logger, delivery.Notification, delivery.Channel, delivery.Route, delivery.Subject, delivery.Body);
        return Task.CompletedTask;
    }
}
