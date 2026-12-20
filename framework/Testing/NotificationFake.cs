using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Transports;
using Larasharp.Framework.Notifications;

namespace Larasharp.Framework.Testing;

/// <summary>Captures rendered notifications across job scopes without delivering email or text.</summary>
public sealed class NotificationFake : INotificationTransport
{
    private readonly ArrayTransport messages = new();

    /// <summary>Gets all captured deliveries in order.</summary>
    public IReadOnlyList<Delivery> Sent => messages.Sent;

    /// <summary>Replaces all registered default and named notification transports with a shared fake.</summary>
    public static NotificationFake Register(IServiceCollection services)
    {
        var fake = new NotificationFake();
        FakeRegistration.ReplaceService<INotificationTransport>(services, fake, _ => fake);
        return fake;
    }

    public Task SendAsync(Delivery delivery, CancellationToken cancellationToken) =>
        messages.SendAsync(delivery, cancellationToken);

    public IReadOnlyList<Delivery> SentTo<T>(Recipient recipient) where T : Notification =>
        messages.SentTo<T>(recipient);

    public void AssertSentTo<T>(Recipient recipient, Func<Delivery, bool>? filter = null) where T : Notification =>
        FakeCheck.That(SentTo<T>(recipient).Any(delivery => filter is null || filter(delivery)),
            $"Expected {typeof(T).Name} for {recipient}.");

    public void AssertNotSentTo<T>(Recipient recipient, Func<Delivery, bool>? filter = null) where T : Notification =>
        FakeCheck.That(!SentTo<T>(recipient).Any(delivery => filter is null || filter(delivery)),
            $"Unexpected {typeof(T).Name} for {recipient}.");

    public void AssertSentTimes<T>(Recipient recipient, int times, Func<Delivery, bool>? filter = null) where T : Notification
    {
        var count = SentTo<T>(recipient).Count(delivery => filter is null || filter(delivery));
        FakeCheck.That(count == times, $"Expected {times} {typeof(T).Name} delivery(s) for {recipient}, found {count}.");
    }

    public void AssertNothingSent() =>
        FakeCheck.That(messages.Sent.Count == 0, "Expected no notifications.");
}
