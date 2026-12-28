using Larasharp.Framework.Foundation.Drivers;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Xunit;

namespace Larasharp.Tests.Unit.Foundation;

public sealed class FoundationTests
{
    [Fact]
    public async Task ProviderRegistryRunsFullLifecycleAndReverseShutdown()
    {
        var log = new List<string>();
        var builder = Host.CreateApplicationBuilder();
        var registry = new ProviderRegistry();
        Assert.False(registry.IsSealed);

        registry.Booting((_, _) =>
        {
            log.Add("booting");
            return Task.CompletedTask;
        });
        registry.Register(builder.Services, new FirstTrackedProvider(log), new SecondTrackedProvider(log));
        registry.Booted((_, _) =>
        {
            log.Add("booted-callback");
            return Task.CompletedTask;
        });

        Assert.Equal(2, registry.Providers.Count);
        registry.Attach(builder.Services);
        Assert.True(registry.IsSealed);

        Assert.Throws<InvalidOperationException>(() => registry.Booting((_, _) => Task.CompletedTask));
        Assert.Throws<InvalidOperationException>(() => registry.Booted((_, _) => Task.CompletedTask));
        Assert.Throws<ArgumentNullException>(() => registry.Booting(null!));
        Assert.Throws<ArgumentNullException>(() => registry.Booted(null!));

        using var host = builder.Build();
        var token = TestContext.Current.CancellationToken;
        await host.StartAsync(token);
        Assert.Equal(["reg:a", "reg:b", "booting", "boot:a", "boot:b", "booted:a", "booted:b", "booted-callback"], log);

        await host.StopAsync(token);
        Assert.Equal(["reg:a", "reg:b", "booting", "boot:a", "boot:b", "booted:a", "booted:b", "booted-callback", "stop:b", "stop:a"], log);
    }

    [Fact]
    public async Task ProviderRegistryGuardsAndAggregatesShutdownErrors()
    {
        var servicesA = new ServiceCollection();
        var servicesB = new ServiceCollection();
        var registry = new ProviderRegistry();
        Assert.Throws<ArgumentNullException>(() => registry.Register(servicesA, [null!]));

        registry.Register(servicesA, new FirstTrackedProvider([]));
        Assert.Throws<InvalidOperationException>(() => registry.Register(servicesB, new SecondTrackedProvider([])));
        Assert.Throws<InvalidOperationException>(() => registry.Attach(servicesB));

        var singleLog = new List<string>();
        var singleStartup = new ProviderStartup(
            servicesA.BuildServiceProvider(),
            [new FirstTrackedProvider(singleLog), new FailingStopProvider("second", singleLog)],
            [],
            []);
        await singleStartup.StartingAsync(TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(() => singleStartup.StopAsync(TestContext.Current.CancellationToken));
        Assert.Contains("stop:a", singleLog);
        await singleStartup.StopAsync(TestContext.Current.CancellationToken);

        var multiLog = new List<string>();
        var multiStartup = new ProviderStartup(
            servicesA.BuildServiceProvider(),
            [new FailingStopProvider("first", multiLog), new FailingStopProvider("second", multiLog)],
            [],
            []);
        await multiStartup.StartingAsync(TestContext.Current.CancellationToken);
        var aggregate = await Assert.ThrowsAsync<AggregateException>(() => multiStartup.StopAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, aggregate.InnerExceptions.Count);
        Assert.Equal(["stop-fail:second", "stop-fail:first"], multiLog);

        // Partial boot failure rolls back already-booted providers in reverse order and preserves original exception.
        var rollbackLog = new List<string>();
        var rollbackStartup = new ProviderStartup(
            servicesA.BuildServiceProvider(),
            [new FirstTrackedProvider(rollbackLog), new SecondTrackedProvider(rollbackLog), new FailingBootProvider(rollbackLog)],
            [],
            []);
        await Assert.ThrowsAsync<InvalidDataException>(() => rollbackStartup.StartingAsync(TestContext.Current.CancellationToken));
        Assert.Equal(["boot:a", "boot:b", "boot-fail", "stop:b", "stop:a"], rollbackLog);

        // Even if rollback StopAsync throws, the original boot failure still propagates.
        var failingRollbackLog = new List<string>();
        var failingRollbackStartup = new ProviderStartup(
            servicesA.BuildServiceProvider(),
            [new FailingStopProvider("first", failingRollbackLog), new FailingBootProvider(failingRollbackLog)],
            [],
            []);
        await Assert.ThrowsAsync<InvalidDataException>(() => failingRollbackStartup.StartingAsync(TestContext.Current.CancellationToken));
        Assert.Equal(["boot-fail", "stop-fail:first"], failingRollbackLog);
    }

    [Fact]
    public void DiscoveryMaterializesEagerlySupportsDiAndHandlesTypeLoadErrors()
    {
        var assembly = typeof(FoundationTests).Assembly;
        var types = Discovery.Types<IDiscoveryProbe>(assembly);
        Assert.Equal([typeof(InternalCtorProbe), typeof(PublicCtorProbe)], types);

        var first = Discovery.Create<IDiscoveryProbe>(assembly);
        Assert.Equal(2, first.Count);
        Assert.Same(first[0], first.ElementAt(0));

        var error = Assert.Throws<InvalidOperationException>(() => Discovery.Create<IDiProbe>(assembly));
        Assert.Contains(nameof(DiOnlyProbe), error.Message, StringComparison.Ordinal);

        var services = new ServiceCollection();
        services.AddSingleton("injected");
        using var provider = services.BuildServiceProvider();
        var resolved = Discovery.Create<IDiProbe>(assembly, provider);
        var single = Assert.Single(resolved);
        Assert.Equal("injected", single.Value);

        var partial = new PartialLoadAssembly([typeof(PublicCtorProbe), null]);
        var partialTypes = Discovery.Types<IDiscoveryProbe>(partial);
        Assert.Equal([typeof(PublicCtorProbe)], partialTypes);

        Assert.Throws<ArgumentNullException>(() => Discovery.Types<IDiscoveryProbe>(null!));
        Assert.Throws<ArgumentNullException>(() => Discovery.Create<IDiProbe>(assembly, null!));
    }

    [Fact]
    public async Task AmbientTransactionFoundationProviderAndDriverLifecycleWorkSafely()
    {
        var outer = new StubTransaction();
        var inner = new StubTransaction();
        Assert.Null(AmbientTransaction.Current);
        Assert.Throws<ArgumentNullException>(() => AmbientTransaction.Enter(null!));

        using (var outerScope = AmbientTransaction.Enter(outer))
        {
            Assert.Same(outer, AmbientTransaction.Current);
            using (var suppressed = AmbientTransaction.Suppress())
            {
                Assert.Null(AmbientTransaction.Current);
                suppressed.Dispose();
                suppressed.Dispose();
            }
            Assert.Same(outer, AmbientTransaction.Current);

            using (AmbientTransaction.Enter(inner))
                Assert.Same(inner, AmbientTransaction.Current);

            Assert.Same(outer, AmbientTransaction.Current);
            outerScope.Dispose();
        }
        Assert.Null(AmbientTransaction.Current);

        var customClock = new Clock();
        var services = new ServiceCollection();
        services.AddSingleton(customClock);
        var foundation = new FoundationServiceProvider();
        foundation.Register(services);
        using var provider = services.BuildServiceProvider();
        Assert.Same(customClock, provider.GetRequiredService<Clock>());
        Assert.Same(customClock, provider.GetRequiredService<TimeProvider>());
        Assert.Throws<ArgumentNullException>(() => foundation.Register(null!));

        var token = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<ArgumentNullException>(() => DriverLifecycle.InitializeAsync(null!, token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => DriverLifecycle.DisposeAllAsync(null!).AsTask());
        Assert.Throws<ArgumentNullException>(() => new DriverHealthCheck<object>(null!));

        var plainCheck = new DriverHealthCheck<object>(new object());
        var health = await plainCheck.CheckHealthAsync(new HealthCheckContext(), token);
        Assert.Equal(HealthStatus.Healthy, health.Status);

        var disposed = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DriverLifecycle.DisposeAllAsync([new FaultingDisposable(true), new FaultingDisposable(false, () => disposed++)]).AsTask());
        Assert.Equal(1, disposed);

        var aggregate = await Assert.ThrowsAsync<AggregateException>(() =>
            DriverLifecycle.DisposeAllAsync([new FaultingDisposable(true), new FaultingDisposable(true)]).AsTask());
        Assert.Equal(2, aggregate.InnerExceptions.Count);
    }

    private abstract class TrackedProvider(string name, List<string> log) : IServiceProviderModule
    {
        public void Register(IServiceCollection services) => log.Add($"reg:{name}");

        public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            log.Add($"boot:{name}");
            return Task.CompletedTask;
        }

        public Task BootedAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            log.Add($"booted:{name}");
            return Task.CompletedTask;
        }

        public Task StopAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            log.Add($"stop:{name}");
            return Task.CompletedTask;
        }
    }

    private sealed class FirstTrackedProvider(List<string> log) : TrackedProvider("a", log);
    private sealed class SecondTrackedProvider(List<string> log) : TrackedProvider("b", log);

    private sealed class FailingStopProvider(string name, List<string> log) : IServiceProviderModule
    {
        public void Register(IServiceCollection services) => ArgumentNullException.ThrowIfNull(services);

        public Task StopAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            log.Add($"stop-fail:{name}");
            throw new InvalidOperationException($"Stop failed for {name}");
        }
    }

    private sealed class FailingBootProvider(List<string> log) : IServiceProviderModule
    {
        public void Register(IServiceCollection services) => ArgumentNullException.ThrowIfNull(services);

        public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            log.Add("boot-fail");
            throw new InvalidDataException("Boot failed.");
        }
    }

    private interface IDiscoveryProbe;

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated via Discovery reflection in tests.")]
    private sealed class PublicCtorProbe : IDiscoveryProbe;

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated via Discovery reflection in tests.")]
    private sealed class InternalCtorProbe : IDiscoveryProbe
    {
        internal InternalCtorProbe()
        {
        }
    }

    private interface IDiProbe
    {
        string Value { get; }
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated via Discovery DI activation in tests.")]
    private sealed class DiOnlyProbe(string value) : IDiProbe
    {
        public string Value { get; } = value;
    }

    private sealed class PartialLoadAssembly(Type?[] types) : Assembly
    {
        public override Type[] GetTypes() => throw new ReflectionTypeLoadException(types, [null, new InvalidOperationException("load error")]);
    }

    private sealed class StubTransaction : ITransactionContext
    {
        public object? Resource => null;
        public void AfterCommit(Func<CancellationToken, Task> callback) { }
        public void AfterRollback(Func<CancellationToken, Task> callback) { }
    }

    private sealed class FaultingDisposable(bool fail, Action? onDispose = null) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            onDispose?.Invoke();
            return fail ? ValueTask.FromException(new InvalidOperationException("dispose failed")) : ValueTask.CompletedTask;
        }
    }
}
