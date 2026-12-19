namespace Larasharp.Platform.Jobs;

/// <summary>Records dispatched events instead of running listeners, like Laravel's <c>Event::fake()</c>.</summary>
public sealed class EventFake : IEventDispatcher
{
    private readonly Lock gate = new();
    private readonly List<object> dispatched = [];

    /// <inheritdoc />
    public Task DispatchAsync(object value, CancellationToken cancellationToken)
    {
        lock (gate)
            dispatched.Add(value);
        return Task.CompletedTask;
    }

    /// <summary>Lists dispatched events of a type that match a filter.</summary>
    /// <typeparam name="T">The event type.</typeparam>
    /// <param name="filter">The filter, or null for all.</param>
    /// <returns>The matching events.</returns>
    public IReadOnlyList<T> Dispatched<T>(Func<T, bool>? filter = null)
    {
        lock (gate)
            return [.. dispatched.OfType<T>().Where(filter ?? (_ => true))];
    }

    /// <summary>Throws unless a matching event was dispatched.</summary>
    /// <typeparam name="T">The event type.</typeparam>
    /// <param name="filter">The filter, or null for any.</param>
    public void AssertDispatched<T>(Func<T, bool>? filter = null) =>
        FakeCheck.That(Dispatched(filter).Count > 0, $"Expected {typeof(T).Name} to be dispatched.");

    /// <summary>Throws if a matching event was dispatched.</summary>
    /// <typeparam name="T">The event type.</typeparam>
    /// <param name="filter">The filter, or null for any.</param>
    public void AssertNotDispatched<T>(Func<T, bool>? filter = null) =>
        FakeCheck.That(Dispatched(filter).Count == 0, $"Unexpected {typeof(T).Name} was dispatched.");
}

/// <summary>A driver that records pushed jobs, like Laravel's <c>Queue::fake()</c>.</summary>
/// <param name="registry">The registry used to read jobs back.</param>
public sealed class QueueFake(JobRegistry registry) : NullQueueDriver
{
    private readonly Lock gate = new();
    private readonly List<JobPayload> pushed = [];

    /// <summary>Gets the pushed payloads in order.</summary>
    public IReadOnlyList<JobPayload> Payloads
    {
        get
        {
            lock (gate)
                return [.. pushed];
        }
    }

    /// <inheritdoc />
    public override Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken)
    {
        lock (gate)
            pushed.Add(payload);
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

    /// <summary>Throws if anything was pushed.</summary>
    public void AssertNothingPushed() => FakeCheck.That(Payloads.Count == 0, "Expected no queued jobs.");
}

internal static class FakeCheck
{
    public static void That(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
