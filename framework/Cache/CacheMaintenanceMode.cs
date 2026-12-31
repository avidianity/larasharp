using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Cache;

/// <summary>
/// Cache-backed maintenance mode store shared across servers in a dedicated scope that <c>cache:clear</c> never deletes.
/// </summary>
public sealed partial class CacheMaintenanceMode : IMaintenanceMode, ISingleServerOnly
{
    private const string MaintenanceKey = "down";
    private static readonly TimeSpan DefaultRefreshInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan KnownRefreshWaitTimeout = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan UnknownRefreshWaitTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RefreshDeadline = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StaleKnownThreshold = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaintenanceTtl = TimeSpan.FromDays(365);

    private readonly ICacheDriver driver;
    private readonly CacheStore store;
    private readonly TimeProvider time;
    private readonly TimeSpan refreshInterval;
    private readonly ILogger logger;
    private readonly Lock gate = new();
    private bool hasKnownState;
    private bool hasRefreshAttempt;
    private bool inOutage;
    private long stateVersion;
    private MaintenancePayload? knownPayload;
    private long lastAttemptTimestamp;
    private long lastKnownTimestamp;
    private long inflightStartedTimestamp;
    private Task<MaintenancePayload?>? inflightRefresh;

    public CacheMaintenanceMode(
        ICacheDriver driver,
        string appScope,
        Func<DateTimeOffset> clock,
        TimeProvider? time = null,
        TimeSpan? refreshInterval = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(driver);
        ArgumentException.ThrowIfNullOrWhiteSpace(appScope);
        ArgumentNullException.ThrowIfNull(clock);
        var interval = refreshInterval ?? DefaultRefreshInterval;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero, nameof(refreshInterval));
        this.driver = driver;
        store = new CacheStore(driver, "maintenance:" + appScope, clock);
        this.time = time ?? TimeProvider.System;
        this.refreshInterval = interval;
        this.logger = logger ?? NullLogger.Instance;
    }

    public StoreReach Reach => driver.Reach;
    public bool IsSingleServerOnly => driver is ISingleServerOnly { IsSingleServerOnly: true };
    public string SingleServerReason => driver is ISingleServerOnly single ? single.SingleServerReason : string.Empty;
    public string SingleServerFix => driver is ISingleServerOnly single ? single.SingleServerFix : string.Empty;

    public async ValueTask<bool> IsActiveAsync(CancellationToken cancellationToken = default) =>
        await CurrentAsync(cancellationToken).ConfigureAwait(false) is not null;

    public ValueTask<MaintenancePayload?> CurrentAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var plan = PlanRead();
        if (plan.Started is not null)
            _ = RefreshAsync(plan.Started, plan.StartedVersion);
        if (plan.Refresh is null)
            return ValueTask.FromResult(plan.Fallback);
        return AwaitBoundedAsync(plan.Refresh, plan.WaitLimit, plan.Fallback, cancellationToken);
    }

    public async Task ActivateAsync(MaintenancePayload payload, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        cancellationToken.ThrowIfCancellationRequested();
        payload.Validate();
        var serialized = MaintenancePayloadCodec.Serialize(payload);
        await store.PutAsync(MaintenanceKey, serialized, MaintenanceTtl, cancellationToken).ConfigureAwait(false);
        UpdateKnownState(payload);
    }

    public async Task DeactivateAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await store.ForgetAsync(MaintenanceKey, cancellationToken).ConfigureAwait(false);
        UpdateKnownState(null);
    }

    /// <summary>Reads the state from the store and fails when the store fails. <see cref="CurrentAsync"/> serves the last known state instead.</summary>
    public async Task<MaintenancePayload?> ReadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var raw = await store.GetAsync(MaintenanceKey, cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
        return raw is null ? null : MaintenancePayloadCodec.Deserialize(raw);
    }

    private ReadPlan PlanRead()
    {
        lock (gate)
        {
            if (hasRefreshAttempt && time.GetElapsedTime(lastAttemptTimestamp) < refreshInterval)
                return new ReadPlan(null, null, 0, TimeSpan.Zero, knownPayload);

            if (inflightRefresh is not null)
                return PlanJoinInflight();

            var started = new TaskCompletionSource<MaintenancePayload?>(TaskCreationOptions.RunContinuationsAsynchronously);
            inflightRefresh = started.Task;
            inflightStartedTimestamp = time.GetTimestamp();
            var limit = hasKnownState ? KnownRefreshWaitTimeout : UnknownRefreshWaitTimeout;
            return new ReadPlan(inflightRefresh, started, stateVersion, limit, hasKnownState ? knownPayload : null);
        }
    }

    private ReadPlan PlanJoinInflight()
    {
        if (!hasKnownState)
            return new ReadPlan(inflightRefresh, null, 0, UnknownRefreshWaitTimeout, null);

        if (time.GetElapsedTime(lastKnownTimestamp) > StaleKnownThreshold)
        {
            var remaining = KnownRefreshWaitTimeout - time.GetElapsedTime(inflightStartedTimestamp);
            if (remaining > TimeSpan.Zero)
                return new ReadPlan(inflightRefresh, null, 0, remaining, knownPayload);
        }

        return new ReadPlan(null, null, 0, TimeSpan.Zero, knownPayload);
    }

    private async ValueTask<MaintenancePayload?> AwaitBoundedAsync(
        Task<MaintenancePayload?> refresh,
        TimeSpan limit,
        MaintenancePayload? fallback,
        CancellationToken cancellationToken)
    {
        try
        {
            return await refresh.WaitAsync(limit, time, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return fallback;
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "A cache outage must keep the last known maintenance state instead of taking the application down.")]
    private async Task RefreshAsync(TaskCompletionSource<MaintenancePayload?> completion, long startedVersion)
    {
        MaintenancePayload? result;
        try
        {
            var getTask = ReadAsync(CancellationToken.None);
            _ = getTask.ContinueWith(
                static completed => _ = completed.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            var payload = await getTask.WaitAsync(RefreshDeadline, time).ConfigureAwait(false);
            result = RecordRefreshSuccess(completion.Task, startedVersion, payload, out var recovered);
            if (recovered)
                LogRefreshRecovered(logger);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            result = RecordRefreshFailure(completion.Task, out var outageServing);
            if (outageServing is not null)
                LogRefreshOutage(logger, outageServing, error);
        }

        completion.TrySetResult(result);
    }

    private MaintenancePayload? RecordRefreshSuccess(
        Task<MaintenancePayload?> refreshTask,
        long startedVersion,
        MaintenancePayload? payload,
        out bool recovered)
    {
        lock (gate)
        {
            if (ReferenceEquals(inflightRefresh, refreshTask))
                inflightRefresh = null;
            recovered = inOutage;
            inOutage = false;
            if (stateVersion != startedVersion)
                return knownPayload;
            var now = time.GetTimestamp();
            knownPayload = payload;
            hasKnownState = true;
            hasRefreshAttempt = true;
            lastAttemptTimestamp = now;
            lastKnownTimestamp = now;
            return payload;
        }
    }

    private MaintenancePayload? RecordRefreshFailure(Task<MaintenancePayload?> refreshTask, out string? outageServing)
    {
        lock (gate)
        {
            if (ReferenceEquals(inflightRefresh, refreshTask))
                inflightRefresh = null;
            hasRefreshAttempt = true;
            lastAttemptTimestamp = time.GetTimestamp();
            outageServing = inOutage ? null : (hasKnownState ? "last known state" : "live");
            inOutage = true;
            return hasKnownState ? knownPayload : null;
        }
    }

    private void UpdateKnownState(MaintenancePayload? payload)
    {
        lock (gate)
        {
            var now = time.GetTimestamp();
            stateVersion++;
            knownPayload = payload;
            hasKnownState = true;
            hasRefreshAttempt = true;
            lastAttemptTimestamp = now;
            lastKnownTimestamp = now;
            inflightRefresh = null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Maintenance mode cache refresh failed; serving {Serving}.")]
    private static partial void LogRefreshOutage(ILogger logger, string serving, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Maintenance mode cache refresh recovered.")]
    private static partial void LogRefreshRecovered(ILogger logger);

    private readonly record struct ReadPlan(
        Task<MaintenancePayload?>? Refresh,
        TaskCompletionSource<MaintenancePayload?>? Started,
        long StartedVersion,
        TimeSpan WaitLimit,
        MaintenancePayload? Fallback);
}
