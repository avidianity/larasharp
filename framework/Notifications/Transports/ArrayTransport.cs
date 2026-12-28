using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Notifications.Transports;

/// <summary>The <c>array</c> driver: keeps messages in memory for tests.</summary>
public sealed class ArrayTransport(
    IMailTransport? mail = null,
    INotificationStore? store = null,
    TimeProvider? time = null) : INotificationTransport, ISingleServerOnly
{
    private readonly Lock gate = new();
    private readonly List<Delivery> sent = [];

    public string SingleServerReason => "ArrayTransport stores delivered notifications only in process memory.";
    public string SingleServerFix => "Set NOTIFICATION_TRANSPORT=log or register a shared INotificationTransport.";

    /// <summary>Gets the delivered messages in order.</summary>
    public IReadOnlyList<Delivery> Sent
    {
        get
        {
            lock (gate)
                return [.. sent];
        }
    }

    /// <inheritdoc />
    public async Task SendAsync(Delivery delivery, CancellationToken cancellationToken) =>
        _ = await TrySendAsync(delivery, cancellationToken).ConfigureAwait(false);

    internal async Task<bool> TrySendAsync(Delivery delivery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        cancellationToken.ThrowIfCancellationRequested();
        if (mail is not null && delivery.Channel == Notification.Mail
            && !await NotificationTransports.SendMailAsync(mail, delivery, cancellationToken).ConfigureAwait(false))
            return false;
        if (delivery.Channel == Notification.Database)
            _ = await NotificationTransports.SaveDatabaseAsync(store, delivery, time, cancellationToken).ConfigureAwait(false);
        lock (gate)
            sent.Add(delivery);
        return true;
    }

    /// <summary>Clears all captured deliveries from memory.</summary>
    public void Clear()
    {
        lock (gate)
            sent.Clear();
    }

    /// <summary>Lists messages of one notification type sent to a recipient ID.</summary>
    /// <typeparam name="T">The notification type.</typeparam>
    /// <param name="recipient">The recipient.</param>
    /// <returns>The matching messages.</returns>
    public IReadOnlyList<Delivery> SentTo<T>(Recipient recipient)
        where T : Notification =>
        [.. Sent.Where(delivery =>
            delivery.Recipient.Type == recipient.Type
            && delivery.Recipient.Id == recipient.Id
            && delivery.Notification == JobRegistry.NameOf(typeof(T)))];
}
