using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Cache;

/// <summary>
/// Cache-backed maintenance mode store shared across servers in a dedicated scope that <c>cache:clear</c> never deletes.
/// </summary>
public sealed class CacheMaintenanceMode : IMaintenanceMode, ISingleServerOnly
{
    private const string MaintenanceKey = "down";
    private static readonly TimeSpan DefaultRefreshInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaintenanceTtl = TimeSpan.FromDays(365);

    private readonly ICacheDriver driver;
    private readonly CacheStore store;
    private readonly TimeProvider time;
    private readonly TimeSpan refreshInterval;
    private readonly Lock gate = new();
    private bool hasKnownState;
    private bool hasRefreshAttempt;
    private MaintenancePayload? knownPayload;
    private long lastAttemptTimestamp;
    private Task<MaintenancePayload?>? inflightRefresh;

    public CacheMaintenanceMode(
        ICacheDriver driver,
        string appScope,
        Func<DateTimeOffset> clock,
        TimeProvider? time = null,
        TimeSpan? refreshInterval = null)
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
    }

    public bool IsSingleServerOnly => driver is ISingleServerOnly { IsSingleServerOnly: true };
    public string SingleServerReason => driver is ISingleServerOnly single ? single.SingleServerReason : string.Empty;
    public string SingleServerFix => driver is ISingleServerOnly single ? single.SingleServerFix : string.Empty;

    public async ValueTask<bool> IsActiveAsync(CancellationToken cancellationToken = default) =>
        await CurrentAsync(cancellationToken).ConfigureAwait(false) is not null;

    public ValueTask<MaintenancePayload?> CurrentAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task<MaintenancePayload?> refresh;
        TaskCompletionSource<MaintenancePayload?>? started = null;
        lock (gate)
        {
            if (hasRefreshAttempt && time.GetElapsedTime(lastAttemptTimestamp) < refreshInterval)
                return ValueTask.FromResult(knownPayload);

            if (inflightRefresh is null)
            {
                started = new(TaskCreationOptions.RunContinuationsAsynchronously);
                inflightRefresh = started.Task;
            }
            refresh = inflightRefresh;
        }
        if (started is not null)
            _ = RefreshAsync(started);
        return new ValueTask<MaintenancePayload?>(refresh.WaitAsync(cancellationToken));
    }

    public async Task ActivateAsync(MaintenancePayload payload, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        cancellationToken.ThrowIfCancellationRequested();
        payload.Validate();
        var serialized = MaintenancePayloadCodec.Serialize(payload);
        await store.PutAsync(MaintenanceKey, serialized, MaintenanceTtl).ConfigureAwait(false);
        UpdateKnownState(payload);
    }

    public async Task DeactivateAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await store.ForgetAsync(MaintenanceKey).ConfigureAwait(false);
        UpdateKnownState(null);
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "A cache outage must keep the last known maintenance state instead of taking the application down.")]
    private async Task RefreshAsync(TaskCompletionSource<MaintenancePayload?> completion)
    {
        MaintenancePayload? result;
        try
        {
            var raw = await store.GetAsync(MaintenanceKey).ConfigureAwait(false);
            var payload = raw is null ? null : MaintenancePayloadCodec.Deserialize(raw);
            lock (gate)
            {
                knownPayload = payload;
                hasKnownState = true;
                hasRefreshAttempt = true;
                lastAttemptTimestamp = time.GetTimestamp();
                inflightRefresh = null;
                result = payload;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            lock (gate)
            {
                hasRefreshAttempt = true;
                lastAttemptTimestamp = time.GetTimestamp();
                inflightRefresh = null;
                result = hasKnownState ? knownPayload : null;
            }
        }
        completion.TrySetResult(result);
    }

    private void UpdateKnownState(MaintenancePayload? payload)
    {
        lock (gate)
        {
            knownPayload = payload;
            hasKnownState = true;
            hasRefreshAttempt = true;
            lastAttemptTimestamp = time.GetTimestamp();
        }
    }
}
