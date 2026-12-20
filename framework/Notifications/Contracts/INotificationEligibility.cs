namespace Larasharp.Framework.Notifications.Contracts;

/// <summary>Checks current recipient preferences before a worker renders each channel.</summary>
public interface INotificationEligibility
{
    Task<bool> ShouldSendAsync(Recipient recipient, Notification notification, string channel, CancellationToken cancellationToken);
}
