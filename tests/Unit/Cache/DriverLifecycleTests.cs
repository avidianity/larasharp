using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Tests.Support.Core;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;

namespace Larasharp.Tests.Unit.Cache;

public sealed class DriverLifecycleTests
{
    [Fact]
    public async Task BootAndReadinessUseOnlyDefaultAndConcurrentScopesShareNamedSetup()
    {
        using var fixture = new Fixture();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(fixture.Config);
        services.AddSingleton(fixture.Clock);
        var module = new CacheServiceProvider();
        module.Register(services);
        services.AddCacheDriver<Probe>(fixture.Config.Cache.Store);
        services.AddKeyedSingleton<ICacheDriver>("secondary", (_, _) => new Probe());
        var token = TestContext.Current.CancellationToken;
        Probe secondary;
        using (var provider = services.BuildServiceProvider())
        {
            var primary = (Probe)provider.GetRequiredKeyedService<ICacheDriver>(fixture.Config.Cache.Store);
            secondary = (Probe)provider.GetRequiredKeyedService<ICacheDriver>("secondary");
            primary.Ready.SetResult();
            await module.BootAsync(provider, token);
            Assert.Equal(1, primary.Calls);
            var report = await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync(token);
            Assert.Equal(HealthStatus.Unhealthy, report.Entries["cache"].Status);
            Assert.Equal(1, primary.Calls);
            Assert.Equal(0, secondary.Calls);
            using var first = provider.CreateScope();
            using var second = provider.CreateScope();
            var read = first.ServiceProvider.GetRequiredService<CacheManager>().Store("secondary").GetAsync("key");
            var other = second.ServiceProvider.GetRequiredService<CacheManager>().Store("secondary").GetAsync("key");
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
        var unobserved = new List<Exception>();
        void Handler(object? sender, UnobservedTaskExceptionEventArgs args)
        {
            if (args.Exception.InnerExceptions.Contains(sentinel))
            {
                unobserved.Add(sentinel);
                args.SetObserved();
            }
        }

        TaskScheduler.UnobservedTaskException += Handler;
        try
        {
            using var probe = new Probe();
            var firstReady = probe.Ready;
            await CancelAndFaultAsync(probe, firstReady, sentinel);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            Assert.Empty(unobserved);

            probe.ResetReady();
            probe.Ready.SetResult();
            await DriverLifecycle.InitializeAsync(probe, TestContext.Current.CancellationToken);
            Assert.Equal(2, probe.Calls);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= Handler;
        }
    }

    private static async Task CancelAndFaultAsync(Probe probe, TaskCompletionSource firstReady, Exception fault)
    {
        using var cancel = new CancellationTokenSource();
        var pending = DriverLifecycle.InitializeAsync(probe, cancel.Token);
        await cancel.CancelAsync().ConfigureAwait(false);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending).ConfigureAwait(false);
        firstReady.SetException(fault);
        await Task.Delay(50).ConfigureAwait(false);
    }

    private sealed class Probe : ICacheDriver, IInitializable, IHealthCheck, IDisposable
    {
        internal TaskCompletionSource Ready { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Calls { get; private set; }
        internal int Disposals { get; private set; }
        internal int FailuresRemaining { get; set; }

        internal void ResetReady() => Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task InitializeAsync(CancellationToken cancellationToken)
        {
            Calls++;
            if (FailuresRemaining > 0)
            {
                FailuresRemaining--;
                return Task.FromException(new InvalidOperationException("transient failure"));
            }

            return Ready.Task.WaitAsync(cancellationToken);
        }

        public Task<string?> ExecuteAsync(CacheOperation operation) => Task.FromResult<string?>("ok");

        public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(HealthCheckResult.Unhealthy());

        public void Dispose() => Disposals++;
    }
}
