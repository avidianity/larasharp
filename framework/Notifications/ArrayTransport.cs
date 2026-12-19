using Larasharp.Platform.Queue;

namespace Larasharp.Platform.Notifications;

/// <summary>The <c>array</c> driver: keeps messages in memory for tests.</summary>
public sealed class ArrayTransport : INotificationTransport
{
    private readonly Lock gate = new();
    private readonly List<Delivery> sent = [];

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
    public Task SendAsync(Delivery delivery, CancellationToken cancellationToken)
    {
        lock (gate)
            sent.Add(delivery);
        return Task.CompletedTask;
    }

    /// <summary>Lists messages of one notification type sent to a recipient.</summary>
    /// <typeparam name="T">The notification type.</typeparam>
    /// <param name="recipient">The recipient.</param>
    /// <returns>The matching messages.</returns>
    public IReadOnlyList<Delivery> SentTo<T>(Recipient recipient)
        where T : Notification =>
        [.. Sent.Where(delivery => delivery.Recipient == recipient && delivery.Notification == JobRegistry.NameOf(typeof(T)))];
}
