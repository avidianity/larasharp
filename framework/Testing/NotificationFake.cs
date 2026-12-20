using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Transports;
using Larasharp.Framework.Notifications;

namespace Larasharp.Framework.Testing;

/// <summary>Captures rendered notifications across job scopes without delivering email or text.</summary>
public sealed class NotificationFake : INotificationTransport
{
    private readonly ArrayTransport messages = new();

    public Task SendAsync(Delivery delivery, CancellationToken cancellationToken) =>
        messages.SendAsync(delivery, cancellationToken);

    public IReadOnlyList<Delivery> SentTo<T>(Recipient recipient) where T : Notification =>
        messages.SentTo<T>(recipient);

    public void AssertSentTo<T>(Recipient recipient) where T : Notification =>
        FakeCheck.That(SentTo<T>(recipient).Count > 0, $"Expected {typeof(T).Name} for {recipient}.");

    public void AssertNothingSent() =>
        FakeCheck.That(messages.Sent.Count == 0, "Expected no notifications.");
}
