using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Notifications.Channels;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Support;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Notifications;

/// <summary>Renders a notification for one channel and hands it to the configured transport.</summary>
public sealed class SendNotificationJob : Job
{
    /// <summary>Gets the channel.</summary>
    public required string Channel { get; init; }

    /// <summary>Gets the recipient.</summary>
    public required Recipient Recipient { get; init; }

    /// <summary>Gets the notification's registered name.</summary>
    public required string Notification { get; init; }

    /// <summary>Gets the notification as JSON.</summary>
    public required string Data { get; init; }

    [JsonIgnore]
    internal Notification? Instance { get; init; }

    /// <inheritdoc />
    protected internal override int? Tries => Instance?.Tries;

    /// <inheritdoc />
    protected internal override IReadOnlyList<TimeSpan>? Backoff => Instance?.Backoff;

    /// <inheritdoc />
    protected internal override TimeSpan? Timeout => Instance?.Timeout;

    /// <inheritdoc />
    protected internal override DateTimeOffset? RetryUntil(DateTimeOffset now) => Instance?.RetryUntil(now);

    /// <inheritdoc />
    protected internal override DateTimeOffset? RetryUntil(DateTimeOffset now, JobRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var notification = Instance ?? (Notification)registry.Deserialize(Notification, Data);
        return notification.RetryUntil(now);
    }

    internal DateTimeOffset? RefreshRetryUntil(DateTimeOffset now, JobRegistry registry) =>
        RetryUntil(now, registry);

    /// <inheritdoc />
    public override async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (ActiveScope.Current.Value?.Provider is { } current)
        {
            await DeliverAsync(context, current, cancellationToken).ConfigureAwait(false);
            return;
        }
        if (context.Services?.GetService<IServiceScopeFactory>() is { } factory)
        {
            var scope = factory.CreateAsyncScope();
            await using var lifetime = scope.ConfigureAwait(false);
            await ActiveScope.RunAsync(scope.ServiceProvider, () => DeliverAsync(context, scope.ServiceProvider, cancellationToken))
                .ConfigureAwait(false);
            return;
        }
        await DeliverAsync(context, context.Services, cancellationToken).ConfigureAwait(false);
    }

    private async Task DeliverAsync(JobContext context, IServiceProvider? services, CancellationToken cancellationToken)
    {
        var notification = (Notification)context.Runtime.Registry.Deserialize(Notification, Data);
        var eligibility = services?.GetService<INotificationEligibility>();
        if (eligibility is not null && !await eligibility.ShouldSendAsync(Recipient, notification, Channel, cancellationToken).ConfigureAwait(false))
            return;
        var events = services?.GetService<IEventDispatcher>();
        if (events is not null)
        {
            var sending = new NotificationSending(Recipient, notification, Channel);
            await events.DispatchAsync(sending, cancellationToken).ConfigureAwait(false);
            if (sending.Cancelled)
                return;
        }
        var format = new NotificationFormat(TimeZoneInfo.FindSystemTimeZoneById(Recipient.TimeZone));
        var transport = services?.GetService<INotificationTransport>()
            ?? (INotificationTransport)context.Runtime.Create(typeof(INotificationTransport));
        var channel = ResolveChannel(services ?? context.Runtime.Services);
        var delivery = channel.Render(notification, Recipient, format);
        if (!await NotificationTransports.TrySendAsync(transport, delivery, cancellationToken).ConfigureAwait(false))
            return;
        if (events is not null)
            await events.DispatchAsync(new NotificationSent(Recipient, notification, Channel, delivery), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override Task FailedAsync(JobContext context, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var notification = (Notification)context.Runtime.Registry.Deserialize(Notification, Data);
        return notification.FailedAsync(context, exception, cancellationToken);
    }

    private INotificationChannel ResolveChannel(IServiceProvider? services)
    {
        if (services is IKeyedServiceProvider && services.GetKeyedService<INotificationChannel>(Channel) is { } channel)
            return channel;

        // Standalone queues may supply only an INotificationTransport.
        return Channel switch
        {
            Notifications.Notification.Mail => NotificationChannel.Mail,
            Notifications.Notification.Text => NotificationChannel.Text,
            _ => throw new NotSupportedException($"Unknown notification channel {Channel}."),
        };
    }
}
