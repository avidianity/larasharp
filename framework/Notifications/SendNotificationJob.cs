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

    /// <summary>Gets the stable identifier used when persisting to the database channel across retries.</summary>
    public Guid NotificationId { get; init; } = Guid.CreateVersion7();

    [JsonIgnore]
    internal Notification? Instance { get; init; }

    /// <inheritdoc />
    protected internal override int? Tries => Instance?.Tries;

    /// <inheritdoc />
    protected internal override int? MaxExceptions => Instance?.MaxExceptions;

    /// <inheritdoc />
    protected internal override IReadOnlyList<TimeSpan>? Backoff => Instance?.Backoff;

    /// <inheritdoc />
    protected internal override TimeSpan? Timeout => Instance?.Timeout;

    /// <inheritdoc />
    protected internal override bool FailOnTimeout => Instance?.FailOnTimeout ?? false;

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

    private Task DeliverAsync(JobContext context, IServiceProvider? services, CancellationToken cancellationToken)
    {
        var notification = (Notification)context.Runtime.Registry.Deserialize(Notification, Data);
        var middlewares = notification.Middleware(Recipient, Channel);
        Task Invoke() => NotificationDeliveryPipeline.DeliverAsync(context.Runtime, services, Recipient, notification, Channel, cancellationToken, NotificationId);
        if (middlewares.Count == 0)
            return Invoke();

        Func<Task> pipeline = Invoke;
        for (var i = middlewares.Count - 1; i >= 0; i--)
        {
            var current = middlewares[i];
            var downstream = pipeline;
            pipeline = () => current.HandleAsync(context, downstream);
        }
        return pipeline();
    }

    /// <inheritdoc />
    public override Task FailedAsync(JobContext context, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var notification = (Notification)context.Runtime.Registry.Deserialize(Notification, Data);
        return notification.FailedAsync(context, exception, cancellationToken);
    }
}
