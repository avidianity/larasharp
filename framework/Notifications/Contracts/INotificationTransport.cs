namespace Larasharp.Framework.Notifications.Contracts;

/// <summary>Delivers rendered notifications. The driver is picked by configuration.</summary>
public interface INotificationTransport
{
    /// <summary>Delivers one message.</summary>
    /// <param name="delivery">The message.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when delivered.</returns>
    Task SendAsync(Delivery delivery, CancellationToken cancellationToken);
}
