using Larasharp.Framework.Foundation.Drivers;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Tests.Support.Core;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Xunit;

namespace Larasharp.Tests.Unit.Cache;

public sealed class DriverLifecycleTests
{
    [Fact]
    public async Task BootDefersDefaultSetupToReadinessAndConcurrentScopesShareNamedSetup()
    {
        using var fixture = new Fixture();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(fixture.Config);
        services.AddSingleton(fixture.Clock);
        var module = new CacheServiceProvider();
        module.Register(services);
        services.AddCacheDriver<Probe>(fixture.Config.Get<CacheOptions>().Store);
        services.AddKeyedSingleton<ICacheDriver>("secondary", (_, _) => new Probe());
        var token = TestContext.Current.CancellationToken;
        Probe secondary;
        using (var provider = services.BuildServiceProvider())
        {
            var primary = (Probe)provider.GetRequiredKeyedService<ICacheDriver>(fixture.Config.Get<CacheOptions>().Store);
            secondary = (Probe)provider.GetRequiredKeyedService<ICacheDriver>("secondary");
            primary.Ready.SetResult();
            await module.BootAsync(provider, token);
            Assert.Equal(0, primary.Calls);
            var report = await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync(token);
            Assert.Equal(HealthStatus.Unhealthy, report.Entries["cache"].Status);
            Assert.Equal(1, primary.Calls);
            Assert.Equal(0, secondary.Calls);
            using var first = provider.CreateScope();
            using var second = provider.CreateScope();
            var read = first.ServiceProvider.GetRequiredService<CacheManager>().Store("secondary").GetAsync("key", TestContext.Current.CancellationToken);
            var other = second.ServiceProvider.GetRequiredService<CacheManager>().Store("secondary").GetAsync("key", TestContext.Current.CancellationToken);
            Assert.False(read.IsCompleted);
            Assert.False(other.IsCompleted);
            secondary.Ready.SetResult();
            Assert.Equal("ok", await read.ConfigureAwait(true));
            Assert.Equal("ok", await other.ConfigureAwait(true));
            Assert.Equal(1, secondary.Calls);
            Assert.Equal(0, secondary.Disposals);
        }
        Assert.Equal(1, secondary.Disposals);
    }

    [Fact]
    public async Task CancellingFirstCallerDoesNotPoisonConcurrentCaller()
    {
        using var probe = new Probe();
        using var firstCancel = new CancellationTokenSource();
        var first = DriverLifecycle.InitializeAsync(probe, firstCancel.Token);
        var second = DriverLifecycle.InitializeAsync(probe, TestContext.Current.CancellationToken);

        await firstCancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        probe.Ready.SetResult();
        await second.ConfigureAwait(true);
        Assert.Equal(1, probe.Calls);
    }

    [Fact]
    public async Task TransientInitializationFaultCanBeRetried()
    {
        using var probe = new Probe { FailuresRemaining = 1 };
        var token = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<InvalidOperationException>(() => DriverLifecycle.InitializeAsync(probe, token));
        probe.Ready.SetResult();
        await DriverLifecycle.InitializeAsync(probe, token);
        Assert.Equal(2, probe.Calls);
    }

    [Fact]
    public async Task CancelledSoleCallerFaultResetsSetupAndObservesBackgroundException()
    {
        var sentinel = new InvalidOperationException("background init failure");
        var unobserved = new ConcurrentQueue<Exception>();
        void Handler(object? sender, UnobservedTaskExceptionEventArgs args)
        {
            if (args.Exception.InnerExceptions.Contains(sentinel))
            {
                unobserved.Enqueue(sentinel);
                args.SetObserved();
            }
        }

        TaskScheduler.UnobservedTaskException += Handler;
        try
        {
            using var probe = new Probe();
            var faultedRef = await CancelAndFaultAsync(probe, sentinel).ConfigureAwait(true);

            for (var attempt = 0; attempt < 50 && faultedRef.IsAlive; attempt++)
            {
                if (attempt >= 5)
                    await Task.Delay(10, TestContext.Current.CancellationToken).ConfigureAwait(true);
                else
                    await Task.Yield();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }

            Assert.False(faultedRef.IsAlive);
            Assert.Empty(unobserved);

            probe.Ready.SetResult();
            await DriverLifecycle.InitializeAsync(probe, TestContext.Current.CancellationToken).ConfigureAwait(true);
            Assert.Equal(2, probe.Calls);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= Handler;
        }
    }

    [Fact]
    public async Task SetupDoesNotKeepTheFlowOfTheFirstCaller()
    {
        var ambient = new AsyncLocal<string?> { Value = "first caller" };
        using var probe = new Probe { OnInitialize = () => ambient.Value ??= "setup" };
        probe.Ready.SetResult();

        await DriverLifecycle.InitializeAsync(probe, TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.Equal("setup", probe.Seen);
        Assert.Equal("first caller", ambient.Value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> CancelAndFaultAsync(Probe probe, Exception fault)
    {
        var firstReady = probe.Ready;
        var firstEntered = probe.Entered;
        using var cancel = new CancellationTokenSource();
        var pending = DriverLifecycle.InitializeAsync(probe, cancel.Token);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(60)).ConfigureAwait(false);
        await cancel.CancelAsync().ConfigureAwait(false);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending).ConfigureAwait(false);
        probe.ResetReady();
        firstReady.SetException(fault);
        return new WeakReference(firstReady.Task);
    }

    private sealed class Probe : ICacheDriver, IInitializable, IHealthCheck, IDisposable
    {
        public StoreReach Reach => StoreReach.Process;
        internal TaskCompletionSource Ready { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Entered { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Calls { get; private set; }
        internal int Disposals { get; private set; }
        internal int FailuresRemaining { get; set; }
        internal Func<string?>? OnInitialize { get; init; }
        internal string? Seen { get; private set; }

        internal void ResetReady()
        {
            Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public Task InitializeAsync(CancellationToken cancellationToken)
        {
            Calls++;
            Seen = OnInitialize?.Invoke();
            if (FailuresRemaining > 0)
            {
                FailuresRemaining--;
                return Task.FromException(new InvalidOperationException("transient failure"));
            }

            // The test replaces Ready as soon as it sees Entered.
            var ready = Ready.Task;
            Entered.TrySetResult();
            return ready.WaitAsync(cancellationToken);
        }

        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default) => Task.FromResult<CacheEntry?>(new CacheEntry("ok", TimeSpan.Zero));

        public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(HealthCheckResult.Unhealthy());

        public void Dispose() => Disposals++;
    }
}
