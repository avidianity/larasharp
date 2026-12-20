using Larasharp.Framework.Notifications;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Drivers;

namespace Larasharp.Framework.Testing;

/// <summary>A driver that records pushed jobs, like Laravel's <c>Queue::fake()</c>.</summary>
/// <param name="registry">The registry used to read jobs back.</param>
public sealed class QueueFake(JobRegistry registry) : NullQueueDriver
{
    private readonly JobRegistry registry = registry ?? throw new ArgumentNullException(nameof(registry));
    private readonly Lock gate = new();
    private readonly List<(JobPayload Payload, DateTimeOffset AvailableAt)> pushed = [];

    /// <summary>Gets the pushed payloads in order.</summary>
    public IReadOnlyList<JobPayload> Payloads
    {
        get
        {
            lock (gate)
                return [.. pushed.Select(item => item.Payload)];
        }
    }

    /// <summary>Gets the scheduled availability time for a pushed payload.</summary>
    /// <param name="payloadId">The pushed payload ID.</param>
    /// <returns>When the job becomes available.</returns>
    public DateTimeOffset AvailableAt(Guid payloadId)
    {
        lock (gate)
            return pushed.Single(item => item.Payload.Id == payloadId).AvailableAt;
    }

    /// <inheritdoc />
    public override Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
            pushed.Add((payload, availableAt));
        return Task.CompletedTask;
    }

    /// <summary>Lists pushed jobs of a type that match a filter.</summary>
    /// <typeparam name="T">The job type.</typeparam>
    /// <param name="filter">The filter, or null for all.</param>
    /// <returns>The matching jobs.</returns>
    public IReadOnlyList<T> Pushed<T>(Func<T, bool>? filter = null)
        where T : Job =>
        [.. Payloads.Where(payload => payload.Job == JobRegistry.NameOf(typeof(T)))
            .Select(payload => (T)registry.Deserialize(payload.Job, payload.Data))
            .Where(filter ?? (_ => true))];

    /// <summary>Throws unless a matching job was pushed.</summary>
    /// <typeparam name="T">The job type.</typeparam>
    /// <param name="filter">The filter, or null for any.</param>
    public void AssertPushed<T>(Func<T, bool>? filter = null)
        where T : Job =>
        FakeCheck.That(Pushed(filter).Count > 0, $"Expected {typeof(T).Name} to be pushed.");

    /// <summary>Checks notification intent by recipient ID without rendering or delivering a message.</summary>
    public void AssertNotificationQueued<T>(Recipient recipient, string channel) where T : Notification =>
        AssertPushed<SendNotificationJob>(job => job.Recipient.Id == recipient.Id && job.Channel == channel
            && job.Notification == JobRegistry.NameOf(typeof(T)));

    /// <summary>Throws if anything was pushed.</summary>
    public void AssertNothingPushed() => FakeCheck.That(Payloads.Count == 0, "Expected no queued jobs.");
}
