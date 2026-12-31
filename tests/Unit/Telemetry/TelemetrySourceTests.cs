using Larasharp.Framework.Cache;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Support;
using Larasharp.Framework.Telemetry;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Core;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Xunit;

namespace Larasharp.Tests.Unit.Telemetry;

/// <summary>A package offers its sources with <see cref="TelemetrySource"/>, and only the telemetry package listens to them.</summary>
public sealed class TelemetrySourceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void TheSameNameCountsOnce()
    {
        var services = new ServiceCollection();
        services.AddKeyedSingleton("other", new TelemetrySource("Acme.Once"));
        services.AddTelemetrySource("Acme.Once").AddTelemetrySource("Acme.Once").AddTelemetrySource("Acme.Other.*");
        using var provider = services.BuildServiceProvider();
        Assert.Equal([new TelemetrySource("Acme.Once"), new TelemetrySource("Acme.Other.*")], provider.GetServices<TelemetrySource>());

        Assert.Throws<ArgumentException>(() => services.AddTelemetrySource(" "));
        Assert.Throws<ArgumentNullException>(() => ((IServiceCollection)null!).AddTelemetrySource("Acme"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TelemetryListensOnlyToRegisteredSourcesAndOnlyWhenItIsOn(bool enabled)
    {
        var probe = $"Acme.{enabled}";
        using var named = new Probe($"{probe}.Named");
        using var wildcard = new Probe($"{probe}.Storage.Blobs");
        using var quiet = new Probe($"{probe}.Quiet");
        Probe[] probes = [named, wildcard, quiet];
        var module = new TelemetryServiceProvider();
        var services = new ServiceCollection();
        new ConfigurationServiceProvider(CreateOptions(enabled)).Register(services);
        module.Register(services);
        // A package that comes after the telemetry package counts too.
        services.AddSingleton(new TelemetrySource(named.Name));
        services.AddSingleton(new TelemetrySource(named.Name));
        services.AddTelemetrySource($"{probe}.Storage.*");
        await using (var provider = services.BuildServiceProvider())
        {
            Assert.All(probes, static probe => Assert.Equal((false, false), probe.Listened));
            await module.BootAsync(provider, Token);
            Assert.Equal((enabled, enabled), named.Listened);
            Assert.Equal((enabled, enabled), wildcard.Listened);
            Assert.Equal((false, false), quiet.Listened);
        }

        Assert.All(probes, static probe => Assert.Equal((false, false), probe.Listened));
    }

    [Fact]
    public async Task AnApplicationWithoutTheTelemetryPackageWorksAndNothingListens()
    {
        using var probe = new Probe("Acme.Unheard");
        await using var app = TestApplication.Create().ConfigureServices(static services => services.AddTelemetrySource("Acme.Unheard")).Build();

        Assert.Null(app.Services.GetService<TelemetryProvider>());
        Assert.Contains(new TelemetrySource("Larasharp.Cache"), app.Services.GetServices<TelemetrySource>());
        using var scope = app.Services.CreateScope();
        var cache = scope.ServiceProvider.GetRequiredService<CacheStore>();
        await cache.PutAsync("key", "value", TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        Assert.Equal("value", await cache.GetAsync("key", TestContext.Current.CancellationToken));
        Assert.Equal((false, false), probe.Listened);
    }

    private static SettingsStore CreateOptions(bool enabled)
    {
        using var fixture = new Fixture();
        File.AppendAllText(fixture.PathName, $"\nOTEL_ENABLED={(enabled ? "true" : "false")}\n");
        return SettingsStore.Load(fixture.PathName);
    }

    private sealed class Probe(string name) : IDisposable
    {
        private readonly ActivitySource source = new(name);
        private readonly Meter meter = new(name);

        internal string Name => name;

        internal (bool Trace, bool Metric) Listened => (source.HasListeners(), meter.CreateCounter<long>("probe").Enabled);

        public void Dispose()
        {
            source.Dispose();
            meter.Dispose();
        }
    }
}
