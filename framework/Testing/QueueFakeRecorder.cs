using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Locks;
using Microsoft.Extensions.Logging.Abstractions;

namespace Larasharp.Framework.Testing;

internal sealed class QueueFakeRecorder(JobRegistry? registry, IQueueDriver? inner, TimeProvider? time)
{
    private readonly Lock gate = new();
    private readonly List<PushRecord> pushed = [];
    private readonly List<Type> included = [];
    private readonly List<Type> excluded = [];
    private JobRegistry? activeRegistry = registry;
    private TimeProvider? activeTime = time;

    internal IReadOnlyList<JobPayload> Payloads
    {
        get
        {
            lock (gate)
                return [.. pushed.Select(item => item.Payload)];
        }
    }

    internal DateTimeOffset AvailableAt(Guid payloadId)
    {
        lock (gate)
            return pushed.Single(item => item.Payload.Id == payloadId).AvailableAt;
    }

    internal void BindTime(TimeProvider resolved)
    {
        lock (gate)
            activeTime = resolved;
    }

    internal JobRegistry BindRegistry(JobRegistry resolved)
    {
        lock (gate)
            return activeRegistry ??= resolved;
    }

    internal JobRegistry RequireRegistry()
    {
        lock (gate)
            return activeRegistry ?? throw new InvalidOperationException("QueueFake requires a JobRegistry before reading jobs.");
    }

    internal void Only(Type[] jobTypes)
    {
        ValidateJobTypes(jobTypes, nameof(jobTypes), requireNonEmpty: true);
        lock (gate)
            included.AddRange(jobTypes);
    }

    internal void Except(Type[] jobTypes)
    {
        ValidateJobTypes(jobTypes, nameof(jobTypes), requireNonEmpty: false);
        lock (gate)
            excluded.AddRange(jobTypes);
    }

    internal Task RecordPushAsync(
        string? connection,
        IQueueDriver? forwardDriver,
        IServiceProvider? rootProvider,
        JobPayload payload,
        DateTimeOffset availableAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        cancellationToken.ThrowIfCancellationRequested();
        if (!ShouldFake(payload))
            return ForwardAsync(connection, forwardDriver ?? inner, rootProvider, payload, availableAt, cancellationToken);
        lock (gate)
            pushed.Add(new PushRecord(connection, payload, availableAt, activeTime?.GetUtcNow() ?? payload.CreatedAt));
        return Task.CompletedTask;
    }

    internal Task<long> CountQueueAsync(string? connection, string queue, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
            return Task.FromResult<long>(pushed.Count(item =>
                item.Payload.Queue == queue && (connection is null || item.Connection == connection)));
    }

    internal Task ClearQueueAsync(string? connection, string queue, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
            pushed.RemoveAll(item =>
                item.Payload.Queue == queue && (connection is null || item.Connection == connection));
        return Task.CompletedTask;
    }

    internal List<(PushRecord Record, T Job)> MatchingRecords<T>(Func<PushRecord, bool>? recordFilter, Func<T, bool>? jobFilter)
        where T : Job
    {
        var currentRegistry = RequireRegistry();
        var jobName = JobRegistry.NameOf(typeof(T));
        PushRecord[] snapshot;
        lock (gate)
            snapshot = [.. pushed];

        var matches = new List<(PushRecord, T)>();
        foreach (var record in snapshot)
        {
            if (record.Payload.Job != jobName || (recordFilter is not null && !recordFilter(record)))
                continue;
            var job = (T)currentRegistry.Deserialize(record.Payload.Job, record.Payload.Data);
            if (jobFilter is null || jobFilter(job))
                matches.Add((record, job));
        }
        return matches;
    }

    internal QueueSetup CreateSetup(IServiceProvider provider, IBatchStore batches, Action<TimeProvider> bindTime)
    {
        var resolvedRegistry = BindRegistry(provider.GetRequiredService<JobRegistry>());
        var resolvedTime = provider.GetService<TimeProvider>() ?? TimeProvider.System;
        var defaultConnection = QueueServiceProvider.DefaultConnection(provider);
        bindTime(resolvedTime);

        var connections = provider.GetServices<QueueConnection>()
            .Select(connection => connection with { Driver = new Named(this, connection.Name, connection.Driver, provider) })
            .ToList();
        var names = connections.Select(connection => connection.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var builtIn in new[] { "sync", "null", "database", "redis", defaultConnection })
        {
            if (names.Add(builtIn))
            {
                IQueueDriver? fallback = builtIn == "sync" ? new SyncQueueDriver() : null;
                connections.Add(new QueueConnection(builtIn, new Named(this, builtIn, fallback, provider)));
            }
        }

        return new QueueSetup
        {
            Connections = connections,
            Default = defaultConnection,
            Registry = resolvedRegistry,
            Time = resolvedTime,
            Atomics = new MemoryAtomicStore(resolvedTime),
            Failed = new NullFailedJobStore(),
            Batches = batches,
            Logger = provider.GetService<ILogger<QueueManager>>() ?? NullLogger<QueueManager>.Instance,
        };
    }

    private bool ShouldFake(JobPayload payload)
    {
        Type[] inc;
        Type[] exc;
        JobRegistry? currentRegistry;
        lock (gate)
        {
            if (included.Count == 0 && excluded.Count == 0)
                return true;
            inc = [.. included];
            exc = [.. excluded];
            currentRegistry = activeRegistry;
        }
        var concrete = ResolveJobType(currentRegistry, payload.Job);
        if (MatchesAny(exc, concrete, payload.Job))
            return false;
        return inc.Length == 0 || MatchesAny(inc, concrete, payload.Job);
    }

    private static Type? ResolveJobType(JobRegistry? currentRegistry, string jobName)
    {
        if (currentRegistry is null)
            return null;
        try
        {
            return currentRegistry.Resolve(jobName);
        }
        catch (KeyNotFoundException)
        {
            return null;
        }
    }

    private static bool MatchesAny(Type[] types, Type? concrete, string jobName) =>
        types.Any(type => (concrete is not null && type.IsAssignableFrom(concrete))
            || string.Equals(JobRegistry.NameOf(type), jobName, StringComparison.Ordinal));

    private static Task ForwardAsync(
        string? connection,
        IQueueDriver? target,
        IServiceProvider? rootProvider,
        JobPayload payload,
        DateTimeOffset availableAt,
        CancellationToken cancellationToken)
    {
        if (target is SyncQueueDriver && rootProvider is not null)
            return RunSyncAsync(rootProvider, connection, payload, cancellationToken);
        return target is null ? Task.CompletedTask : target.PushAsync(payload, availableAt, cancellationToken);
    }

    private static async Task RunSyncAsync(
        IServiceProvider rootProvider, string? connection, JobPayload payload, CancellationToken cancellationToken)
    {
        var scope = rootProvider.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var queue = scope.ServiceProvider.GetRequiredService<QueueManager>();
            await queue.Runner.RunSyncAsync(payload, queue.Connection(connection), cancellationToken).ConfigureAwait(false);
        }
    }

    private static void ValidateJobTypes(Type[] types, string paramName, bool requireNonEmpty)
    {
        ArgumentNullException.ThrowIfNull(types, paramName);
        if (requireNonEmpty && types.Length == 0)
            throw new ArgumentException("Specify at least one job type to fake.", paramName);
        if (types.Any(type => type is null))
            throw new ArgumentException("Job types must not contain null elements.", paramName);
    }

    internal sealed record PushRecord(string? Connection, JobPayload Payload, DateTimeOffset AvailableAt, DateTimeOffset PushedAt);

    private sealed class Named(QueueFakeRecorder recorder, string connection, IQueueDriver? inner, IServiceProvider rootProvider) : NullQueueDriver
    {
        public override Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken) =>
            recorder.RecordPushAsync(connection, inner, rootProvider, payload, availableAt, cancellationToken);

        public override Task<long> SizeAsync(string queue, CancellationToken cancellationToken) =>
            recorder.CountQueueAsync(connection, queue, cancellationToken);

        public override Task ClearAsync(string queue, CancellationToken cancellationToken) =>
            recorder.ClearQueueAsync(connection, queue, cancellationToken);
    }
}
