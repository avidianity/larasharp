using Larasharp.Framework.Queue;

namespace Larasharp.Framework.Events;

/// <summary>Runs a queued listener; it stores the event's type name and JSON.</summary>
public sealed class QueuedListenerJob : Job
{
    /// <summary>Gets the listener's registered name.</summary>
    public required string Listener { get; init; }

    /// <summary>Gets the event's registered name.</summary>
    public required string Event { get; init; }

    /// <summary>Gets the listener contract when it differs from the concrete payload type.</summary>
    public string? Contract { get; init; }

    /// <summary>Gets the event as JSON.</summary>
    public required string Data { get; init; }

    /// <summary>Gets the optional maximum attempts for this listener.</summary>
    public int? MaxTries { get; init; }

    /// <summary>Gets the optional maximum unhandled exceptions before this listener fails.</summary>
    public int? MaxExceptionsLimit { get; init; }

    /// <summary>Gets the optional per-attempt timeout in seconds.</summary>
    public int? TimeoutSeconds { get; init; }

    /// <summary>Gets a value indicating whether a timeout fails the listener immediately.</summary>
    public bool FailOnTimeoutFlag { get; init; }

    /// <summary>Gets optional retry backoff delays in milliseconds.</summary>
    public IReadOnlyList<long>? BackoffMilliseconds { get; init; }

    /// <summary>Gets an optional retry deadline in UTC.</summary>
    public DateTimeOffset? RetryUntilAt { get; init; }

    protected internal override int? Tries => MaxTries;

    protected internal override int? MaxExceptions => MaxExceptionsLimit;

    protected internal override TimeSpan? Timeout =>
        TimeoutSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null;

    protected internal override bool FailOnTimeout => FailOnTimeoutFlag;

    protected internal override IReadOnlyList<TimeSpan>? Backoff =>
        BackoffMilliseconds is { Count: > 0 } values ? [.. values.Select(static ms => TimeSpan.FromMilliseconds(ms))] : null;

    protected internal override DateTimeOffset? RetryUntil(DateTimeOffset now) => RetryUntilAt;

    /// <inheritdoc />
    public override Task HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (listener, contract, payload) = Resolve(context);
        var middlewares = ListenerTypes.Middleware(listener, contract, payload);
        if (middlewares.Count == 0)
            return ListenerTypes.InvokeAsync(listener, contract, payload, cancellationToken);

        Func<Task> next = () => ListenerTypes.InvokeAsync(listener, contract, payload, cancellationToken);
        foreach (var middleware in middlewares.Reverse())
        {
            if (middleware is null)
                continue;
            var inner = next;
            next = () => middleware.HandleAsync(context, inner);
        }
        return next();
    }

    /// <inheritdoc />
    public override Task FailedAsync(JobContext context, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(exception);
        var (listener, contract, payload) = Resolve(context);
        return ListenerTypes.FailedAsync(listener, contract, payload, exception, cancellationToken);
    }

    internal static QueuedListenerJob For(
        ListenerEntry entry, object value, IReadOnlyList<TimeSpan>? backoff = null, DateTimeOffset? retryUntil = null) => new()
    {
        Listener = JobRegistry.NameOf(entry.Listener),
        Event = JobRegistry.NameOf(value.GetType()),
        Contract = entry.Event == value.GetType() ? null : JobRegistry.NameOf(entry.Event),
        Data = JobRegistry.Serialize(value),
        MaxTries = entry.QueueOptions?.ResolvedTries,
        MaxExceptionsLimit = entry.QueueOptions?.ResolvedMaxExceptions,
        TimeoutSeconds = entry.QueueOptions?.ResolvedTimeoutSeconds,
        FailOnTimeoutFlag = entry.QueueOptions?.FailOnTimeout ?? false,
        BackoffMilliseconds = backoff is { Count: > 0 } ? [.. backoff.Select(ToMilliseconds)] : null,
        RetryUntilAt = retryUntil,
    };

    private static long ToMilliseconds(TimeSpan delay)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero, nameof(delay));
        return (long)Math.Ceiling(delay.TotalMilliseconds);
    }

    private (object Listener, Type Contract, object Payload) Resolve(JobContext context)
    {
        var registry = context.Runtime.Registry;
        var listener = context.Runtime.Create(registry.Resolve(Listener));
        var contract = registry.Resolve(Contract ?? Event);
        var payload = registry.Deserialize(Event, Data);
        return (listener, contract, payload);
    }
}
