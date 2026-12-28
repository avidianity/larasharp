using Larasharp.Framework.Configuration;
using Larasharp.Framework.Encryption;
using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class AppSettingsTests
{
    [Fact]
    public void InvalidAddressPrecedesInvalidDebugFlag()
    {
        var env = new Env(new Dictionary<string, string> { ["APP_URL"] = "relative", ["APP_DEBUG"] = "maybe" });
        Assert.Equal("APP_URL", Assert.Throws<InvalidDataException>(() => AppOptions.Read(env)).Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void MissingValuesCanBeProvidedBeforeStartup(string? blank)
    {
        var variables = new Dictionary<string, string>();
        if (blank is not null)
        {
            foreach (var key in new[] { "APP_NAME", "APP_ENV", "APP_KEY", "APP_CIPHER", "APP_INSTANCE", "MAINTENANCE_DRIVER" })
                variables[key] = blank;
        }
        var store = new SettingsStore(variables);
        using var provider = new ServiceCollection().BuildServiceProvider();
        var app = store.Get<AppOptions>();
        Assert.Equal("file", app.MaintenanceDriver);
        Assert.Empty(app.Instance);
        Assert.Equal("APP_NAME is required.", Assert.Throws<InvalidDataException>(() => app.Check(provider)).Message);
        store.Change<AppOptions>((current, _) => current with { Name = "Example" });
        Assert.Equal("APP_ENV is required.", Assert.Throws<InvalidDataException>(() => store.Get<AppOptions>().Check(provider)).Message);
        store.Change<AppOptions>((current, _) => current with { Environment = "testing" });
        store.Get<AppOptions>().Check(provider);
        var encryption = store.Get<EncryptionOptions>();
        Assert.Null(encryption.Key);
        Assert.Equal("AES-256-GCM", encryption.Cipher);
    }

    [Theory]
    [InlineData("relative")]
    [InlineData("ftp://example.test")]
    [InlineData("https://user@example.test")]
    [InlineData("https://example.test/?private")]
    [InlineData("https://example.test/#private")]
    public void InvalidAppUrlsNameOnlyTheSetting(string address) =>
        OptionValidationTests.AssertSettingsError<AppOptions>($"APP_URL={address}", "APP_URL");

    [Fact]
    public void ChecksEncryptionOverridesAndFreezesDottedEntries()
    {
        var store = SettingsStore.FromEnvironment(new Dictionary<string, string> { ["APP_NAME"] = "Example", ["APP_ENV"] = "testing" });
        store.Section("billing", new() { ["currency"] = "USD" });
        var copy = store.Configure(settings => settings.Change<EncryptionOptions>((options, _) =>
            options with { Key = new Secret("invalid") }));
        var services = new ServiceCollection();
        new ConfigurationServiceProvider(copy).Register(services);
        new EncryptionServiceProvider().Register(services);
        using var provider = services.BuildServiceProvider();
        Assert.Equal("USD", provider.GetRequiredService<ConfigRepository>().String("billing.currency"));
        Assert.Throws<InvalidOperationException>(() => copy.Section("billing", new()));
        Assert.Equal("APP_KEY", Assert.Throws<InvalidDataException>(() =>
            ConfigurationServiceProvider.CheckSettings(provider, TestContext.Current.CancellationToken)).Message);
    }
}
