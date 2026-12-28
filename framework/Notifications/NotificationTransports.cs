using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Mail.Transports;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Transports;
using Larasharp.Framework.Mail;

namespace Larasharp.Framework.Notifications;

/// <summary>Creates a notification transport from its configured driver name.</summary>
public static class NotificationTransports
{
    /// <summary>Creates the driver.</summary>
    /// <param name="driver"><c>log</c> or <c>array</c>.</param>
    /// <param name="logger">The log for the <c>log</c> driver.</param>
    /// <param name="mail">Optional email transport for the mail channel.</param>
    /// <returns>The transport.</returns>
    public static INotificationTransport Create(string driver, ILogger logger, IMailTransport? mail = null) =>
        Create(driver, logger, mail, null, null);

    /// <summary>Creates the driver with optional database notification store and clock.</summary>
    public static INotificationTransport Create(
        string driver, ILogger logger, IMailTransport? mail, INotificationStore? store, TimeProvider? time = null) => driver switch
    {
        "log" => new LogTransport(logger, mail, store, time),
        "array" => new ArrayTransport(mail, store, time),
        _ => throw new ArgumentException($"Unsupported notification driver {driver}.", nameof(driver)),
    };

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
        var record = new StoredNotification(delivery.Id ?? Guid.CreateVersion7(), delivery.Recipient.Id, delivery.Subject, delivery.Body, now);
        await store.SaveAsync(record, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
