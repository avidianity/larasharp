using Larasharp.Framework.Configuration;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

/// <summary>Every package reads its own settings, and the store keeps them for the application.</summary>
public sealed class SettingsStoreTests
{
    [Fact]
    public void SectionIsReadOnceAndChangedInCode()
    {
        var store = Store("redis");
        Assert.Same(store.Get<SampleSettings>(), store.Get<SampleSettings>());

        store.Change<SampleSettings>((sample, env) => sample with { Port = env.Int("SAMPLE_OTHER_PORT", 7) });
        Assert.Equal(("redis", 7), (store.Get<SampleSettings>().Host, store.Get<SampleSettings>().Port));
    }

    [Fact]
    public void MissingAndWrongSettingsNameTheVariable()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var empty = new SettingsStore(new Dictionary<string, string>());
        var missing = Assert.Throws<InvalidDataException>(() => empty.Get<SampleSettings>().Check(services));
        Assert.Equal("CACHE_STORE is required.", missing.Message);
        Assert.Equal(true, missing.Data["larasharp.config.safe"]);

        var wrong = new SettingsStore(new Dictionary<string, string> { ["SAMPLE_HOST"] = "redis", ["SAMPLE_PORT"] = "many" });
        Assert.Equal("SAMPLE_PORT must be a whole number.", Assert.Throws<InvalidDataException>(wrong.Get<SampleSettings>).Message);
    }

    [Fact]
    public void ProcessEnvironmentDoesNotReplaceTheValuesOfTheCaller()
    {
        var previous = Environment.GetEnvironmentVariable("SAMPLE_HOST");
        Environment.SetEnvironmentVariable("SAMPLE_HOST", "process");
        try
        {
            using var fixture = new Larasharp.Tests.Support.Core.Fixture();
            var options = ApplicationOptions.Load(fixture.PathName, new Dictionary<string, string> { ["SAMPLE_HOST"] = "caller" });
            Assert.Equal("caller", options.Settings.Get<SampleSettings>().Host);
            Assert.Equal("redis", Store("redis").Get<SampleSettings>().Host);
        }
        finally
        {
            Environment.SetEnvironmentVariable("SAMPLE_HOST", previous);
        }
    }

    [Fact]
    public void TwoPackagesCannotOwnTheSameSection()
    {
        var store = Store("redis");
        _ = store.Get<SampleSettings>();
        Assert.Equal(
            $"The settings section 'Sample' belongs to {typeof(SampleSettings).FullName}, so {typeof(RivalSettings).FullName} needs another name.",
            Assert.Throws<InvalidOperationException>(store.Get<RivalSettings>).Message);
    }

    [Fact]
    public void ChangeAfterTheProvidersStartedToRegisterIsRefused()
    {
        var store = Store("redis");
        store.Freeze();
        Assert.StartsWith("The settings section 'sample' cannot change after the service providers started to register.",
            Assert.Throws<InvalidOperationException>(() => store.Change<SampleSettings>((sample, _) => sample)).Message, StringComparison.Ordinal);
        Assert.Equal("redis", store.Get<SampleSettings>().Host);
    }

    [Fact]
    public void ChangeOfACopyDoesNotReachTheOriginal()
    {
        var store = Store("redis");
        _ = store.Get<SampleSettings>();
        var copy = store.Copy();
        copy.Change<SampleSettings>((sample, _) => sample with { Host = "array" });
        Assert.Equal(("redis", "array"), (store.Get<SampleSettings>().Host, copy.Get<SampleSettings>().Host));
    }

    [Fact]
    public void DisplayHidesSecretsAndKnowsOnlySectionsInUse()
    {
        var store = Store("redis");
        Assert.Null(store.Display("sample"));
        _ = store.Get<SampleSettings>();
        Assert.Equal("***", store.Display("SAMPLE")!["SAMPLE_LOGIN"]);
        Assert.Equal("redis", store.Display("sample")!["SAMPLE_HOST"]);
        Assert.DoesNotContain("SAMPLE_PORT", store.Display("sample")!.Keys);
    }

    [Fact]
    public void ServicesReceiveTheSettingsOnce()
    {
        var services = new ServiceCollection().AddSingleton(Store("redis"));
        Assert.True(services.HasSettings());
        services.AddSettings<SampleSettings>().AddSettings<SampleSettings>();
        Assert.Single(services, static service => service.ServiceType == typeof(SettingsCheck));
        using var provider = services.BuildServiceProvider();
        Assert.Same(services.Settings<SampleSettings>(), Assert.Single(provider.GetServices<SampleSettings>()));
    }

    [Fact]
    public void HostWithoutSettingsSkipsThemUntilAProviderReadsThem()
    {
        var services = new ServiceCollection();
        Assert.False(services.HasSettings());
        Assert.Empty(services.AddSettings<SampleSettings>());
        Assert.StartsWith("The settings section 'sample' is not available, because this host has no settings.",
            Assert.Throws<InvalidOperationException>(services.Settings<SampleSettings>).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("redis", "CACHE_STORE=redis needs the package Larasharp.Cache.Redis.")]
    [InlineData("acme", "CACHE_STORE=acme names a driver that no installed package registers.")]
    public async Task StartupNamesThePackageOfAMissingDriver(string driver, string message)
    {
        var options = Larasharp.Tests.Unit.Events.EventDeferralTests.LocalOptions($"SAMPLE_HOST={driver}");
        var configuration = new ConfigurationServiceProvider(options);
        var services = new ServiceCollection();
        configuration.Register(services);
        services.AddSettings<SampleSettings>();
        await using (var broken = services.BuildServiceProvider())
        {
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => configuration.BootAsync(broken, TestContext.Current.CancellationToken));
            Assert.Equal(message, error.Message);
        }

        services.AddKeyedSingleton(driver, new Uri("https://example.test"));
        await using var working = services.BuildServiceProvider();
        await configuration.BootAsync(working, TestContext.Current.CancellationToken);
    }

    private static SettingsStore Store(string host) =>
        new(new Dictionary<string, string> { ["SAMPLE_HOST"] = host, ["SAMPLE_LOGIN"] = "private" });
}
