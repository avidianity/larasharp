using Larasharp.Framework.Mail;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Mail.Transports;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Transports;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Notifications;

/// <summary>Shared delivery helpers for the built-in notification transports.</summary>
internal static class NotificationTransports
{
    internal static async Task<bool> TrySendAsync(INotificationTransport transport, Delivery delivery, CancellationToken cancellationToken)
    {
        if (transport is ArrayTransport arrayTransport)
            return await arrayTransport.TrySendAsync(delivery, cancellationToken).ConfigureAwait(false);
        if (transport is LogTransport logTransport)
            return await logTransport.TrySendAsync(delivery, cancellationToken).ConfigureAwait(false);
        await transport.SendAsync(delivery, cancellationToken).ConfigureAwait(false);
        return true;
    }

    internal static async Task<bool> SendMailAsync(IMailTransport transport, Delivery delivery, CancellationToken cancellationToken)
    {
        var email = delivery.Email ?? new Email(delivery.Route, delivery.Subject, delivery.Body);
        if (transport is MailTransport mailTransport)
            return await mailTransport.TrySendAsync(email, cancellationToken).ConfigureAwait(false);
        await transport.SendAsync(email, cancellationToken).ConfigureAwait(false);
        return true;
    }

    internal static async Task<bool> SaveDatabaseAsync(
        INotificationStore? store, Delivery delivery, TimeProvider? time, CancellationToken cancellationToken)
    {
        if (store is null)
        {
            throw new InvalidOperationException(
                "Sending a notification to the 'database' channel requires an INotificationStore. " +
                "Install Larasharp.Notifications.Database or register an INotificationStore.");
        }
        var now = (time ?? TimeProvider.System).GetUtcNow();
        var record = new StoredNotification(
            delivery.Id ?? Ulid.New(),
            delivery.Recipient.Type,
            delivery.Recipient.Id,
            delivery.Subject,
            delivery.Body,
            now);
        await store.SaveAsync(record, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
