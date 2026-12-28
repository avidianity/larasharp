using Larasharp.Framework.Notifications;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Testing;

/// <summary>A driver and batch store that records pushed jobs, chains, and batches, like Laravel's <c>Queue::fake()</c>.</summary>
public sealed class QueueFake : NullQueueDriver, IBatchStore, IQueueDriverSelector
{
    private readonly QueueFakeRecorder recorder;
    private readonly FakeBatchStore batchStore = new();

    /// <summary>Initializes a new instance of the <see cref="QueueFake"/> class.</summary>
    /// <param name="registry">The registry used to read jobs back.</param>
    public QueueFake(JobRegistry registry)
        : this(registry, null, null)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="QueueFake"/> class with an optional inner driver and clock.</summary>
    /// <param name="registry">The registry used to read jobs back.</param>
    /// <param name="inner">Optional driver that receives non-faked jobs when selective faking is enabled.</param>
    /// <param name="time">Optional clock used to timestamp recorded pushes and batch transitions.</param>
    public QueueFake(JobRegistry registry, IQueueDriver? inner, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        recorder = new QueueFakeRecorder(registry, inner, time);
        if (time is not null)
            batchStore.SetTime(time);
    }

    private QueueFake() => recorder = new QueueFakeRecorder(null, null, null);

    /// <summary>Gets the pushed payloads in order.</summary>
    public IReadOnlyList<JobPayload> Payloads => recorder.Payloads;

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
        RemoveUnkeyed<IBatchStore>(services);
        services.AddSingleton(fake);
        services.AddSingleton<IBatchStore>(provider =>
        {
            fake.BindTime(provider.GetService<TimeProvider>() ?? TimeProvider.System);
            return fake;
        });
        services.AddSingleton(provider => fake.recorder.CreateSetup(provider, fake, fake.BindTime));
        services.TryAddScoped(provider => new QueueManager(provider.GetRequiredService<QueueSetup>() with { Services = provider }));
        return fake;
    }

    /// <summary>Restricts faking to the specified job types and forwards all other jobs.</summary>
    public QueueFake Only(params Type[] jobTypes)
    {
        recorder.Only(jobTypes);
        return this;
    }

    /// <summary>Excludes the specified job types from faking so they forward to the underlying driver.</summary>
    public QueueFake Except(params Type[] jobTypes)
    {
        recorder.Except(jobTypes);
        return this;
    }

    /// <summary>Gets the scheduled availability time for a pushed payload.</summary>
    public DateTimeOffset AvailableAt(Guid payloadId) => recorder.AvailableAt(payloadId);

    IQueueDriver IQueueDriverSelector.ForDispatch(JobPayload payload) => recorder.ForDispatch(payload, this);

    /// <inheritdoc />
    public override Task PushAsync(JobPayload payload, TimeSpan delay, CancellationToken cancellationToken) =>
        recorder.RecordPushAsync(null, null, null, payload, delay, cancellationToken);

    /// <inheritdoc />
    public override Task<long> SizeAsync(string queue, CancellationToken cancellationToken) =>
        recorder.CountQueueAsync(null, queue, cancellationToken);

    /// <inheritdoc />
    public override Task ClearAsync(string queue, CancellationToken cancellationToken) =>
        recorder.ClearQueueAsync(null, queue, cancellationToken);

    /// <inheritdoc />
    public Task<JobBatch?> FindAsync(Guid id, CancellationToken cancellationToken) => batchStore.FindAsync(id, cancellationToken);

    /// <inheritdoc />
    public Task CancelAsync(Guid id, CancellationToken cancellationToken) => batchStore.CancelAsync(id, cancellationToken);

    /// <inheritdoc />
    public Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken) => batchStore.PruneAsync(before, cancellationToken);

    internal Task<JobBatch?> AddJobsAsync(Guid id, int additionalJobs, CancellationToken cancellationToken) =>
        batchStore.AddJobsAsync(id, additionalJobs, cancellationToken);

    Task IBatchStore.CreateAsync(Guid id, string name, int total, BatchOptions options, CancellationToken cancellationToken) =>
        ((IBatchStore)batchStore).CreateAsync(id, name, total, options, cancellationToken);

    Task<JobBatch?> IBatchStore.AddAsync(Guid id, int additionalJobs, CancellationToken cancellationToken) =>
        ((IBatchStore)batchStore).AddAsync(id, additionalJobs, cancellationToken);

    Task<BatchCounts?> IBatchStore.RecordSuccessAsync(Guid id, Guid jobId, CancellationToken cancellationToken) =>
        ((IBatchStore)batchStore).RecordSuccessAsync(id, jobId, cancellationToken);

    Task<BatchCounts?> IBatchStore.RecordFailureAsync(Guid id, Guid jobId, bool cancel, CancellationToken cancellationToken) =>
        ((IBatchStore)batchStore).RecordFailureAsync(id, jobId, cancel, cancellationToken);

    /// <summary>Lists pushed jobs of a type that match a filter.</summary>
    public IReadOnlyList<T> Pushed<T>(Func<T, bool>? filter = null)
        where T : Job =>
        [.. recorder.MatchingRecords(null, filter).Select(item => item.Job)];

    /// <summary>Lists deserialized jobs pushed as part of the specified batch.</summary>
    public IReadOnlyList<Job> BatchJobs(Guid batchId)
    {
        var activeRegistry = recorder.RequireRegistry();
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
        FakeCheck.That(recorder.MatchingRecords(record => record.Payload.Queue == queue, filter).Count > 0,
            $"Expected {typeof(T).Name} to be pushed on queue '{queue}'.");
    }

    /// <summary>Throws unless a matching job was pushed onto the named connection.</summary>
    public void AssertPushedOnConnection<T>(string connection, Func<T, bool>? filter = null)
        where T : Job
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connection);
        FakeCheck.That(recorder.MatchingRecords(record => record.Connection == connection, filter).Count > 0,
            $"Expected {typeof(T).Name} to be pushed on connection '{connection}'.");
    }

    /// <summary>Throws unless a matching job was pushed with a positive delay.</summary>
    public void AssertPushedDelayed<T>(Func<T, bool>? filter = null)
        where T : Job =>
        FakeCheck.That(recorder.MatchingRecords(record => record.AvailableAt > record.PushedAt, filter).Count > 0,
            $"Expected {typeof(T).Name} to be pushed with a delay.");

    /// <summary>Throws unless a matching job was pushed with at least the specified delay.</summary>
    public void AssertPushedDelayed<T>(TimeSpan minimumDelay, Func<T, bool>? filter = null)
        where T : Job
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(minimumDelay, TimeSpan.Zero);
        FakeCheck.That(recorder.MatchingRecords(record => record.AvailableAt - record.PushedAt >= minimumDelay, filter).Count > 0,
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
        var matched = recorder.MatchingRecords(record => ChainMatches(record.Payload.Chain, expectedNames), filter).Count > 0;
        FakeCheck.That(matched, $"Expected {typeof(T).Name} with chain [{string.Join(", ", expectedChain.Select(type => type.Name))}].");
    }

    /// <summary>Throws unless a matching job was pushed with chained payloads satisfying each predicate in order.</summary>
    public void AssertPushedWithChain<TFirst>(Func<TFirst, bool> firstPredicate, params Func<JobPayload, bool>[] chainPredicates)
        where TFirst : Job
    {
        ArgumentNullException.ThrowIfNull(firstPredicate);
        ArgumentNullException.ThrowIfNull(chainPredicates);
        if (chainPredicates.Length == 0)
            throw new ArgumentException("Specify at least one chain predicate.", nameof(chainPredicates));
        if (chainPredicates.Any(predicate => predicate is null))
            throw new ArgumentException("Chain predicates must not contain null elements.", nameof(chainPredicates));
        var matched = recorder.MatchingRecords(record => ChainMatchesPredicates(record.Payload.Chain, chainPredicates), firstPredicate).Count > 0;
        FakeCheck.That(matched, $"Expected {typeof(TFirst).Name} with matching chain of {chainPredicates.Length} job(s).");
    }

    /// <summary>Builds a payload predicate matching a chained job type and optional deserialized job filter.</summary>
    public Func<JobPayload, bool> MatchesJob<T>(Func<T, bool>? filter = null)
        where T : Job
    {
        var jobName = JobRegistry.NameOf(typeof(T));
        return payload =>
        {
            if (payload is null || payload.Job != jobName)
                return false;
            return filter is null || filter((T)recorder.RequireRegistry().Deserialize(payload.Job, payload.Data));
        };
    }

    /// <summary>Throws unless a matching job was pushed without any chained jobs.</summary>
    public void AssertPushedWithoutChain<T>(Func<T, bool>? filter = null)
        where T : Job =>
        FakeCheck.That(recorder.MatchingRecords(record => record.Payload.Chain.Count == 0, filter).Count > 0,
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

    private void BindTime(TimeProvider resolved)
    {
        recorder.BindTime(resolved);
        batchStore.SetTime(resolved);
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

    private static bool ChainMatchesPredicates(IReadOnlyList<JobPayload> actual, Func<JobPayload, bool>[] predicates)
    {
        if (actual.Count != predicates.Length)
            return false;
        for (var i = 0; i < predicates.Length; i++)
        {
            if (!predicates[i](actual[i]))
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
}
