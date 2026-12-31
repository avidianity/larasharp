using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

/// <summary>Every package reads its own settings, and the store keeps them for the application.</summary>
public sealed class SettingsStoreTests
{
    [Fact]
    public void SingleSettingReaderPrefersTheProcessThenTheFile()
    {
        var directory = Directory.CreateTempSubdirectory();
        var key = "SAMPLE_" + Guid.NewGuid().ToString("N");
        try
        {
            Assert.Null(SettingsStore.ReadEnvironmentValue(directory.FullName, key));
            FileProtection.WriteOwnerOnly(Path.Combine(directory.FullName, ".env"), $"{key}=file\n");
            Assert.Equal("file", SettingsStore.ReadEnvironmentValue(directory.FullName, key));
            Environment.SetEnvironmentVariable(key, "process");
            Assert.Equal("process", SettingsStore.ReadEnvironmentValue(directory.FullName, env => env.OptionalString(key)));
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, null);
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void SingleSettingReaderChecksFileProtectionForEnvFilesButAllowsSample()
    {
        var directory = Directory.CreateTempSubdirectory();
        var key = "SAMPLE_" + Guid.NewGuid().ToString("N");
        try
        {
            var samplePath = Path.Combine(directory.FullName, ".env.example");
            File.WriteAllText(samplePath, $"{key}=sample\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(samplePath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead);
            Assert.Equal("sample", SettingsStore.ReadEnvironmentValue(directory.FullName, key));

            var envPath = Path.Combine(directory.FullName, ".env");
            if (!OperatingSystem.IsWindows())
            {
                File.WriteAllText(envPath, $"{key}=secret\n");
                File.SetUnixFileMode(envPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead);
                Assert.Throws<UnauthorizedAccessException>(() => SettingsStore.ReadEnvironmentValue(directory.FullName, key));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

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
            var options = SettingsStore.Load(fixture.PathName, new Dictionary<string, string> { ["SAMPLE_HOST"] = "caller" });
            Assert.Equal("caller", options.Get<SampleSettings>().Host);
            options = options.Configure(static config =>
            {
                Assert.Equal("caller", config.CreateEnv().String("SAMPLE_HOST", ""));
                config.Change<SampleSettings>(static (sample, env) => sample with { Host = env.String("SAMPLE_HOST", "") + "-changed" });
            });
            Assert.Equal("caller-changed", options.Get<SampleSettings>().Host);
            Assert.Equal("caller", options.Display["SAMPLE_HOST"]);
            Assert.Equal("redis", Store("redis").Get<SampleSettings>().Host);
        }
        finally
        {
            Environment.SetEnvironmentVariable("SAMPLE_HOST", previous);
        }
    }

    /// <summary>The command "about" can run without a file, and then shows what a start with this process environment would use.</summary>
    [Fact]
    public void SampleDefaultsFollowTheProcessEnvironment()
    {
        var directory = Directory.CreateTempSubdirectory();
        File.Copy(Path.Combine(ProjectRoot.Find(AppContext.BaseDirectory), ".env.example"), Path.Combine(directory.FullName, ".env.example"));
        var key = "SAMPLE_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(key, "process");
        try
        {
            var options = EnvironmentSelection.Load(directory.FullName, allowSample: true)
                .Configure(config => config.Change<AppOptions>((app, env) =>
                {
                    Assert.Equal("process", env.OptionalString(key));
                    return app;
                }));
            Assert.Equal(("process", ".env.example"), (options.Display[key], options.FileName));

            var merged = SettingsStore.LoadLocalDefaults(directory.FullName,
                new Dictionary<string, string> { ["APP_LOCALE"] = "fr", ["DB_PASSWORD"] = "private" });
            Assert.Equal(("fr", true), (merged.Get<AppOptions>().Locale, merged.Get<Larasharp.Framework.Database.PostgresSettings>().IsConfigured));
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, null);
            directory.Delete(recursive: true);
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
        Assert.Null(store.SectionDisplay("sample"));
        _ = store.Get<SampleSettings>();
        Assert.Equal("***", store.SectionDisplay("SAMPLE")!["SAMPLE_LOGIN"]);
        Assert.Equal("redis", store.SectionDisplay("sample")!["SAMPLE_HOST"]);
        Assert.DoesNotContain("SAMPLE_PORT", store.SectionDisplay("sample")!.Keys);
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
    [InlineData("redis", "CACHE_STORE=redis needs package Larasharp.Cache.Redis.")]
    [InlineData("acme", "CACHE_STORE names a driver that no installed package registers.")]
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

    /// <summary>The value can hold a secret by mistake, and the console shows the error.</summary>
    [Theory]
    [InlineData("smtp://user:hunter2@mail.test")]
    [InlineData("Host=db;Password=hunter2")]
    [InlineData("hunter 2")]
    [InlineData("ghp_secretToken123")]
    public void ErrorHidesAValueThatIsNoDriverName(string value)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var error = Assert.Throws<InvalidDataException>(() => services.CheckDriver<Uri>("CACHE_STORE", value));
        Assert.Equal("CACHE_STORE names a driver that no installed package registers.", error.Message);
    }

    [Theory]
    [InlineData("AUTH_GUARD")]
    [InlineData("BROADCAST_CONNECTION")]
    [InlineData("CACHE_STORE")]
    [InlineData("DB_CONNECTION")]
    [InlineData("FILESYSTEM_DISK")]
    [InlineData("HASH_DRIVER")]
    [InlineData("LOG_CHANNEL")]
    [InlineData("MAIL_MAILER")]
    [InlineData("NOTIFICATION_TRANSPORT")]
    [InlineData("QUEUE_CONNECTION")]
    public void CheckDriverHidesUnknownValuesAndListsRegisteredDriversAcrossAllSettings(string setting)
    {
        var services = new ServiceCollection()
            .AddSingleton(Store("alpha"))
            .AddKeyedSingleton("beta", new Uri("https://beta.test"))
            .AddKeyedSingleton("alpha", new Uri("https://alpha.test"));
        services.AddSettings<SampleSettings>();
        services.AddDriverSetting<Uri>(setting).AddDriverSetting<Uri>(setting);
        using var provider = services.BuildServiceProvider();

        const string secret = "ghp_secretToken123";
        var error = Assert.Throws<InvalidDataException>(() => provider.CheckDriver<Uri>(setting, secret));
        Assert.DoesNotContain(secret, error.Message, StringComparison.Ordinal);
        Assert.Equal($"{setting} names a driver that no installed package registers. Registered: alpha, beta.", error.Message);
    }

    [Fact]
    public void FactoryRegistrationOfSettingsFailsInsteadOfFallingBackToDefaults()
    {
        var options = Larasharp.Tests.Unit.Events.EventDeferralTests.LocalOptions("SAMPLE_HOST=redis");
        var withOptionsFactory = new ServiceCollection().AddSingleton<SettingsStore>(_ => options);
        var optionsError = Assert.Throws<InvalidOperationException>(withOptionsFactory.AddSettings<SampleSettings>);
        Assert.Contains("SettingsStore", optionsError.Message, StringComparison.Ordinal);
        Assert.Contains("AddSingleton(store)", optionsError.Message, StringComparison.Ordinal);

        var withStoreFactory = new ServiceCollection().AddSingleton<SettingsStore>(_ => Store("redis"));
        var storeError = Assert.Throws<InvalidOperationException>(withStoreFactory.AddSettings<SampleSettings>);
        Assert.Contains("SettingsStore", storeError.Message, StringComparison.Ordinal);
        Assert.Contains("AddSingleton", storeError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ALateFactoryCanReturnTheSameInstance()
    {
        var options = Larasharp.Tests.Unit.Events.EventDeferralTests.LocalOptions("SAMPLE_HOST=redis");
        using var provider = new ServiceCollection()
            .AddSingleton(options)
            .AddSettings<SampleSettings>()
            .AddSingleton(_ => options)
            .BuildServiceProvider();

        Assert.Same(options, provider.GetRequiredService<SettingsStore>());
        Assert.Equal("redis", provider.GetRequiredService<SampleSettings>().Host);
    }

    [Fact]
    public void TwoDifferentStoresAreRefusedWhileProvidersRegister()
    {
        var options = Larasharp.Tests.Unit.Events.EventDeferralTests.LocalOptions("SAMPLE_HOST=redis");
        var services = new ServiceCollection().AddSingleton(options).AddSingleton(Store("other"));
        var error = Assert.Throws<InvalidOperationException>(services.AddSettings<SampleSettings>);
        Assert.Contains("would read different settings", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFactoryThatGivesAnotherStoreIsRefusedWhenTheSettingsAreRead(bool storeFactory)
    {
        var options = Larasharp.Tests.Unit.Events.EventDeferralTests.LocalOptions("SAMPLE_HOST=redis");
        var services = new ServiceCollection();
        if (storeFactory)
            services.AddSingleton(options).AddSettings<SampleSettings>().AddSingleton(static _ => Store("other"));
        else
            services.AddSingleton(Store("other")).AddSettings<SampleSettings>().AddSingleton(_ => options);
        using var provider = services.BuildServiceProvider();
        var error = Assert.Throws<InvalidOperationException>(provider.GetRequiredService<SampleSettings>);
        Assert.Contains("would read different settings", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FirstResolutionFreezesAHandBuiltHost()
    {
        var store = Store("first");
        var services = new ServiceCollection().AddSingleton(store).AddSettings<SampleSettings>();
        store.Change<SampleSettings>((current, _) => current with { Host = "second" });
        using var provider = services.BuildServiceProvider();
        Assert.Equal("second", provider.GetRequiredService<SampleSettings>().Host);
        Assert.Throws<InvalidOperationException>(() => store.Change<SampleSettings>((_, _) => new("third", 7, null)));
    }

    private static SettingsStore Store(string host) =>
        new(new Dictionary<string, string> { ["SAMPLE_HOST"] = host, ["SAMPLE_LOGIN"] = "private" });
}
