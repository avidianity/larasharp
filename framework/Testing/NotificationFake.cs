using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Transports;
using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Testing;

/// <summary>Captures rendered notifications across job scopes without delivering email or text.</summary>
public sealed class NotificationFake : INotificationTransport
{
    private readonly ArrayTransport messages = new(store: new MemoryNotificationStore());

    /// <summary>Gets all captured deliveries in order.</summary>
    public IReadOnlyList<Delivery> Sent => messages.Sent;

    /// <summary>Replaces all registered default and named notification transports with a shared fake.</summary>
    public static NotificationFake Register(IServiceCollection services) =>
        FakeRegistration.RegisterShared<INotificationTransport, NotificationFake>(services, new());

    /// <inheritdoc />
    public Task SendAsync(Delivery delivery, CancellationToken cancellationToken) =>
        messages.SendAsync(delivery, cancellationToken);

    /// <summary>Lists deliveries of one notification type across all recipients.</summary>
    public IReadOnlyList<Delivery> SentOf<T>(Func<Delivery, bool>? filter = null)
        where T : Notification
    {
        var name = JobRegistry.NameOf(typeof(T));
        return [.. messages.Sent.Where(delivery => delivery.Notification == name && (filter is null || filter(delivery)))];
    }

    /// <summary>Lists deliveries of one notification type sent to a recipient.</summary>
    public IReadOnlyList<Delivery> SentTo<T>(Recipient recipient)
        where T : Notification
    {
        ArgumentNullException.ThrowIfNull(recipient);
        var name = JobRegistry.NameOf(typeof(T));
        return [.. messages.Sent.Where(delivery =>
            delivery.Notification == name && MatchesRecipient(delivery.Recipient, recipient))];
    }

    /// <summary>Throws unless a matching notification was sent to the recipient.</summary>
    public void AssertSentTo<T>(Recipient recipient, Func<Delivery, bool>? filter = null)
        where T : Notification =>
        FakeCheck.That(SentTo<T>(recipient).Any(delivery => filter is null || filter(delivery)),
            $"Expected {typeof(T).Name} for {recipient}.");

    /// <summary>Throws if a matching notification was sent to the recipient.</summary>
    public void AssertNotSentTo<T>(Recipient recipient, Func<Delivery, bool>? filter = null)
        where T : Notification =>
        FakeCheck.That(!SentTo<T>(recipient).Any(delivery => filter is null || filter(delivery)),
            $"Unexpected {typeof(T).Name} for {recipient}.");

    /// <summary>Throws if a matching notification was sent to any recipient.</summary>
    public void AssertNotSent<T>(Func<Delivery, bool>? filter = null)
        where T : Notification =>
        FakeCheck.That(SentOf<T>(filter).Count == 0, $"Unexpected {typeof(T).Name} delivery.");

    /// <summary>Throws unless matching notifications were sent to the recipient the exact number of times.</summary>
    public void AssertSentTimes<T>(Recipient recipient, int times, Func<Delivery, bool>? filter = null)
        where T : Notification
    {
        var count = SentTo<T>(recipient).Count(delivery => filter is null || filter(delivery));
        FakeCheck.That(count == times, $"Expected {times} {typeof(T).Name} delivery(s) for {recipient}, found {count}.");
    }

    /// <summary>Throws unless matching notifications were sent across all recipients the exact number of times.</summary>
    public void AssertSentTimes<T>(int times, Func<Delivery, bool>? filter = null)
        where T : Notification
    {
        var count = SentOf<T>(filter).Count;
        FakeCheck.That(count == times, $"Expected {times} {typeof(T).Name} delivery(s), found {count}.");
    }

    /// <summary>Throws unless the exact total number of deliveries were captured.</summary>
    public void AssertCount(int expected)
    {
        var actual = messages.Sent.Count;
        FakeCheck.That(actual == expected, $"Expected {expected} notification delivery(s), found {actual}.");
    }

    /// <summary>Throws if any notification was delivered to <paramref name="recipient"/>.</summary>
    public void AssertNothingSentTo(Recipient recipient)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        FakeCheck.That(!messages.Sent.Any(delivery => MatchesRecipient(delivery.Recipient, recipient)),
            $"Expected no notifications for {recipient}.");
    }

    /// <summary>Throws unless a matching on-demand anonymous notification was sent.</summary>
    public void AssertSentOnDemand<T>(Func<Delivery, bool>? filter = null)
        where T : Notification =>
        FakeCheck.That(SentOf<T>(delivery => delivery.Recipient.IsAnonymous && (filter is null || filter(delivery))).Count > 0,
            $"Expected on-demand {typeof(T).Name}.");

    /// <summary>Throws unless matching on-demand anonymous notifications were sent the exact number of times.</summary>
    public void AssertSentOnDemandTimes<T>(int times, Func<Delivery, bool>? filter = null)
        where T : Notification
    {
        var count = SentOf<T>(delivery => delivery.Recipient.IsAnonymous && (filter is null || filter(delivery))).Count;
        FakeCheck.That(count == times, $"Expected {times} on-demand {typeof(T).Name} delivery(s), found {count}.");
    }

    /// <summary>Throws if any notification was delivered.</summary>
    public void AssertNothingSent() =>
        FakeCheck.That(messages.Sent.Count == 0, "Expected no notifications.");

    /// <summary>Clears all captured notification deliveries.</summary>
    public void Reset() => messages.Clear();

    private static bool MatchesRecipient(Recipient actual, Recipient expected)
    {
        if (!string.Equals(actual.Type, expected.Type, StringComparison.Ordinal)
            || !string.Equals(actual.Id, expected.Id, StringComparison.Ordinal))
            return false;
        if (!expected.IsAnonymous)
            return true;
        var actualRoutes = EffectiveRoutes(actual);
        var expectedRoutes = EffectiveRoutes(expected);
        return expectedRoutes.Count == 0
            ? actualRoutes.Count == 0
            : expectedRoutes.All(pair =>
                actualRoutes.TryGetValue(pair.Key, out var value)
                && string.Equals(pair.Value, value, StringComparison.Ordinal));
    }

    private static Dictionary<string, string> EffectiveRoutes(Recipient recipient)
    {
        var routes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(recipient.Email))
            routes[Notification.Mail] = recipient.Email;
        if (!string.IsNullOrWhiteSpace(recipient.Phone))
            routes[Notification.Text] = recipient.Phone;
        foreach (var (channel, address) in recipient.Routes)
        {
            if (!string.IsNullOrWhiteSpace(address))
                routes[channel] = address;
        }
        return routes;
    }
}
