using Larasharp.Framework.Notifications;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Locks;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;

namespace Larasharp.Framework.Testing;

/// <summary>A driver and batch store that records pushed jobs, chains, and batches, like Laravel's <c>Queue::fake()</c>.</summary>
public sealed class QueueFake : NullQueueDriver, IBatchStore
{
    private readonly Lock gate = new();
    private readonly List<PushRecord> pushed = [];
    private readonly FakeBatchStore batchStore = new();
    private JobRegistry? registry;

    /// <summary>Initializes a new instance of the <see cref="QueueFake"/> class.</summary>
    /// <param name="registry">The registry used to read jobs back.</param>
    public QueueFake(JobRegistry registry)
    {
        this.registry = registry ?? throw new ArgumentNullException(nameof(registry));
    }

    private QueueFake()
    {
    }

    /// <summary>Gets the pushed payloads in order.</summary>
    public IReadOnlyList<JobPayload> Payloads
    {
        get
        {
            lock (gate)
                return [.. pushed.Select(item => item.Payload)];
        }
    }

    /// <summary>Gets all recorded batches in dispatch order.</summary>
    public IReadOnlyList<JobBatch> Batches => batchStore.Snapshot();

    /// <summary>Replaces queue connections, setup, and batch storage in DI with a shared fake.</summary>
    /// <param name="services">The service collection after queue registration.</param>
    /// <param name="registry">Optional job registry override when not already registered as an instance.</param>
    /// <returns>The shared fake recorder.</returns>
    public static QueueFake Register(IServiceCollection services, JobRegistry? registry = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var resolved = registry ?? services.LastOrDefault(item =>
            item.ServiceType == typeof(JobRegistry) && !item.IsKeyedService)?.ImplementationInstance as JobRegistry;
        var fake = resolved is null ? new QueueFake() : new QueueFake(resolved);
        RemoveUnkeyed<QueueSetup>(services);
        RemoveUnkeyed<QueueFake>(services);
        services.AddSingleton(fake);
        services.AddSingleton(fake.CreateSetup);
        services.TryAddScoped(provider => new QueueManager(provider.GetRequiredService<QueueSetup>() with { Services = provider }));
        return fake;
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
    public override Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken) =>
        RecordPushAsync(null, payload, availableAt, cancellationToken);

    /// <inheritdoc />
    public override Task<long> SizeAsync(string queue, CancellationToken cancellationToken) =>
        CountQueueAsync(null, queue, cancellationToken);

    /// <inheritdoc />
    public override Task ClearAsync(string queue, CancellationToken cancellationToken) =>
        ClearQueueAsync(null, queue, cancellationToken);

    /// <inheritdoc />
    public Task<JobBatch?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        batchStore.FindAsync(id, cancellationToken);

    /// <inheritdoc />
    public Task CancelAsync(Guid id, CancellationToken cancellationToken) =>
        batchStore.CancelAsync(id, cancellationToken);

    /// <inheritdoc />
    public Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken) =>
        batchStore.PruneAsync(before, cancellationToken);

    Task IBatchStore.CreateAsync(Guid id, string name, int total, BatchOptions options, CancellationToken cancellationToken) =>
        ((IBatchStore)batchStore).CreateAsync(id, name, total, options, cancellationToken);

    Task<BatchCounts?> IBatchStore.RecordSuccessAsync(Guid id, Guid jobId, CancellationToken cancellationToken) =>
        ((IBatchStore)batchStore).RecordSuccessAsync(id, jobId, cancellationToken);

    Task<BatchCounts?> IBatchStore.RecordFailureAsync(Guid id, Guid jobId, bool cancel, CancellationToken cancellationToken) =>
        ((IBatchStore)batchStore).RecordFailureAsync(id, jobId, cancel, cancellationToken);

    /// <summary>Lists pushed jobs of a type that match a filter.</summary>
    public IReadOnlyList<T> Pushed<T>(Func<T, bool>? filter = null)
        where T : Job =>
        [.. MatchingRecords<T>(null, filter).Select(item => item.Job)];

    /// <summary>Lists deserialized jobs pushed as part of the specified batch.</summary>
    public IReadOnlyList<Job> BatchJobs(Guid batchId)
    {
        var activeRegistry = RequireRegistry();
        return [.. Payloads.Where(payload => payload.BatchId == batchId)
            .Select(payload => (Job)activeRegistry.Deserialize(payload.Job, payload.Data))];
    }

    /// <summary>Throws unless a matching job was pushed.</summary>
    public void AssertPushed<T>(Func<T, bool>? filter = null)
        where T : Job =>
        FakeCheck.That(Pushed(filter).Count > 0, $"Expected {typeof(T).Name} to be pushed.");

    /// <summary>Throws unless matching jobs were pushed the exact number of times.</summary>
    public void AssertPushedTimes<T>(int times, Func<T, bool>? filter = null)
        where T : Job
    {
        var count = Pushed(filter).Count;
        FakeCheck.That(count == times, $"Expected {typeof(T).Name} to be pushed {times} time(s), found {count}.");
    }

    /// <summary>Throws if a matching job was pushed.</summary>
    public void AssertNotPushed<T>(Func<T, bool>? filter = null)
        where T : Job =>
        FakeCheck.That(Pushed(filter).Count == 0, $"Unexpected {typeof(T).Name} was pushed.");

    /// <summary>Throws unless a matching job was pushed onto the named queue.</summary>
    public void AssertPushedOn<T>(string queue, Func<T, bool>? filter = null)
        where T : Job
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queue);
        FakeCheck.That(MatchingRecords<T>(record => record.Payload.Queue == queue, filter).Count > 0,
            $"Expected {typeof(T).Name} to be pushed on queue '{queue}'.");
    }

    /// <summary>Throws unless a matching job was pushed onto the named connection.</summary>
    public void AssertPushedOnConnection<T>(string connection, Func<T, bool>? filter = null)
        where T : Job
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connection);
        FakeCheck.That(MatchingRecords<T>(record => record.Connection == connection, filter).Count > 0,
            $"Expected {typeof(T).Name} to be pushed on connection '{connection}'.");
    }

    /// <summary>Throws unless a matching job was pushed with at least the specified delay.</summary>
    public void AssertPushedDelayed<T>(TimeSpan minimumDelay, Func<T, bool>? filter = null)
        where T : Job
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(minimumDelay, TimeSpan.Zero);
        FakeCheck.That(MatchingRecords<T>(record => record.AvailableAt - record.Payload.CreatedAt >= minimumDelay, filter).Count > 0,
            $"Expected {typeof(T).Name} to be delayed by at least {minimumDelay}.");
    }

    /// <summary>Throws unless the exact total number of payloads was pushed.</summary>
    public void AssertPushedCount(int count)
    {
        var actual = Payloads.Count;
        FakeCheck.That(actual == count, $"Expected {count} queued job(s), found {actual}.");
    }

    /// <summary>Throws unless a job chain with the exact ordered job types was pushed.</summary>
    public void AssertChained(IReadOnlyList<Type> expectedChain)
    {
        ValidateChainTypes(expectedChain, nameof(expectedChain));
        var expectedNames = expectedChain.Select(JobRegistry.NameOf).ToArray();
        var matched = Payloads.Any(payload =>
            payload.Job == expectedNames[0] && ChainMatches(payload.Chain, expectedNames.AsSpan(1)));
        FakeCheck.That(matched, $"Expected job chain [{string.Join(", ", expectedChain.Select(type => type.Name))}].");
    }

    /// <summary>Throws unless a matching job was pushed with the expected trailing chain types.</summary>
    public void AssertPushedWithChain<T>(IReadOnlyList<Type> expectedChain, Func<T, bool>? filter = null)
        where T : Job
    {
        ValidateChainTypes(expectedChain, nameof(expectedChain));
        var expectedNames = expectedChain.Select(JobRegistry.NameOf).ToArray();
        var matched = MatchingRecords<T>(record => ChainMatches(record.Payload.Chain, expectedNames), filter).Count > 0;
        FakeCheck.That(matched, $"Expected {typeof(T).Name} with chain [{string.Join(", ", expectedChain.Select(type => type.Name))}].");
    }

    /// <summary>Throws unless a matching job was pushed without any chained jobs.</summary>
    public void AssertPushedWithoutChain<T>(Func<T, bool>? filter = null)
        where T : Job =>
        FakeCheck.That(MatchingRecords<T>(record => record.Payload.Chain.Count == 0, filter).Count > 0,
            $"Expected {typeof(T).Name} without a chain.");

    /// <summary>Throws unless a matching batch was dispatched.</summary>
    public void AssertBatched(Func<JobBatch, bool>? filter = null) =>
        FakeCheck.That(Batches.Any(filter ?? (_ => true)), "Expected a job batch to be dispatched.");

    /// <summary>Throws unless the exact number of matching batches were dispatched.</summary>
    public void AssertBatchCount(int count, Func<JobBatch, bool>? filter = null)
    {
        var actual = Batches.Count(filter ?? (_ => true));
        FakeCheck.That(actual == count, $"Expected {count} job batch(es), found {actual}.");
    }

    /// <summary>Throws if any batch was dispatched.</summary>
    public void AssertNothingBatched() =>
        FakeCheck.That(Batches.Count == 0, "Expected no job batches.");

    /// <summary>Checks notification intent by recipient ID without rendering or delivering a message.</summary>
    public void AssertNotificationQueued<T>(Recipient recipient, string channel)
        where T : Notification
    {
        ArgumentNullException.ThrowIfNull(recipient);
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        AssertPushed<SendNotificationJob>(job => job.Recipient.Id == recipient.Id
            && job.Channel == channel
            && job.Notification == JobRegistry.NameOf(typeof(T)));
    }

    /// <summary>Throws if a notification of type <typeparamref name="T"/> was queued for the recipient.</summary>
    public void AssertNotificationNotQueued<T>(Recipient recipient, string? channel = null)
        where T : Notification
    {
        ArgumentNullException.ThrowIfNull(recipient);
        AssertNotPushed<SendNotificationJob>(job => job.Recipient.Id == recipient.Id
            && (channel is null || job.Channel == channel)
            && job.Notification == JobRegistry.NameOf(typeof(T)));
    }

    /// <summary>Throws if anything was pushed.</summary>
    public void AssertNothingPushed() => FakeCheck.That(Payloads.Count == 0, "Expected no queued jobs.");

    private QueueSetup CreateSetup(IServiceProvider provider)
    {
        var resolvedRegistry = BindRegistry(provider.GetRequiredService<JobRegistry>());
        var time = provider.GetService<TimeProvider>() ?? TimeProvider.System;
        var defaultConnection = QueueServiceProvider.DefaultConnection(provider);
        batchStore.SetTime(time);

        var connections = provider.GetServices<QueueConnection>()
            .Select(connection => connection with { Driver = new Named(this, connection.Name) })
            .ToList();
        var names = connections.Select(connection => connection.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var builtIn in new[] { "sync", "null", "database", "redis", defaultConnection })
        {
            if (names.Add(builtIn))
                connections.Add(new QueueConnection(builtIn, new Named(this, builtIn)));
        }

        return new QueueSetup
        {
            Connections = connections,
            Default = defaultConnection,
            Registry = resolvedRegistry,
            Time = time,
            Atomics = new MemoryAtomicStore(time),
            Failed = new NullFailedJobStore(),
            Batches = this,
            Logger = provider.GetService<ILogger<QueueManager>>() ?? NullLogger<QueueManager>.Instance,
        };
    }

    private JobRegistry BindRegistry(JobRegistry resolved)
    {
        lock (gate)
            return registry ??= resolved;
    }

    private JobRegistry RequireRegistry()
    {
        lock (gate)
            return registry ?? throw new InvalidOperationException("QueueFake requires a JobRegistry before reading jobs.");
    }

    private Task RecordPushAsync(string? connection, JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
            pushed.Add(new PushRecord(connection, payload, availableAt));
        return Task.CompletedTask;
    }

    private Task<long> CountQueueAsync(string? connection, string queue, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
            return Task.FromResult<long>(pushed.Count(item =>
                item.Payload.Queue == queue && (connection is null || item.Connection == connection)));
    }

    private Task ClearQueueAsync(string? connection, string queue, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
            pushed.RemoveAll(item =>
                item.Payload.Queue == queue && (connection is null || item.Connection == connection));
        return Task.CompletedTask;
    }

    private List<(PushRecord Record, T Job)> MatchingRecords<T>(Func<PushRecord, bool>? recordFilter, Func<T, bool>? jobFilter)
        where T : Job
    {
        var activeRegistry = RequireRegistry();
        var jobName = JobRegistry.NameOf(typeof(T));
        PushRecord[] snapshot;
        lock (gate)
            snapshot = [.. pushed];

        var matches = new List<(PushRecord, T)>();
        foreach (var record in snapshot)
        {
            if (record.Payload.Job != jobName || (recordFilter is not null && !recordFilter(record)))
                continue;
            var job = (T)activeRegistry.Deserialize(record.Payload.Job, record.Payload.Data);
            if (jobFilter is null || jobFilter(job))
                matches.Add((record, job));
        }
        return matches;
    }

    private static bool ChainMatches(IReadOnlyList<JobPayload> actual, ReadOnlySpan<string> expectedNames)
    {
        if (actual.Count != expectedNames.Length)
            return false;
        for (var i = 0; i < expectedNames.Length; i++)
        {
            if (actual[i].Job != expectedNames[i])
                return false;
        }
        return true;
    }

    private static void ValidateChainTypes(IReadOnlyList<Type> types, string paramName)
    {
        ArgumentNullException.ThrowIfNull(types, paramName);
        if (types.Count == 0)
            throw new ArgumentException("Specify at least one job type in the chain.", paramName);
        if (types.Any(type => type is null))
            throw new ArgumentException("Chain types must not contain null elements.", paramName);
    }

    private static void RemoveUnkeyed<TService>(IServiceCollection services)
    {
        var existing = services.Where(item => item.ServiceType == typeof(TService) && !item.IsKeyedService).ToArray();
        foreach (var item in existing)
            services.Remove(item);
    }

    private sealed record PushRecord(string? Connection, JobPayload Payload, DateTimeOffset AvailableAt);

    private sealed class Named(QueueFake fake, string connection) : NullQueueDriver
    {
        public override Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken) =>
            fake.RecordPushAsync(connection, payload, availableAt, cancellationToken);

        public override Task<long> SizeAsync(string queue, CancellationToken cancellationToken) =>
            fake.CountQueueAsync(connection, queue, cancellationToken);

        public override Task ClearAsync(string queue, CancellationToken cancellationToken) =>
            fake.ClearQueueAsync(connection, queue, cancellationToken);
    }
}
