using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Encryption;
using Larasharp.Framework.Encryption.Contracts;
using Larasharp.Tests.Support.Core;
using Microsoft.Extensions.Hosting;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Xunit;

namespace Larasharp.Tests.Unit.Encryption;

public sealed class EncryptionConfigAndProviderTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ReadsEncryptionOptionsNormalizesCipherAndMasksSecrets()
    {
        using var defaultsFixture = new Fixture();
        var defaults = SettingsStore.Load(defaultsFixture.PathName);
        Assert.Null(defaults.Get<EncryptionOptions>().Key);
        Assert.Empty(defaults.Get<EncryptionOptions>().PreviousKeys);
        Assert.Equal("AES-256-GCM", defaults.Get<EncryptionOptions>().Cipher);
        Assert.False(new ConfigRepository(defaults).Has("app.cipher"));

        var primaryKey = Encrypter.GenerateFormattedKey("AES-128-CBC");
        var prevOne = Encrypter.GenerateFormattedKey("AES-128-CBC");
        var prevTwo = Convert.ToHexStringLower(Encrypter.GenerateKey("AES-128-CBC"));

        using var configuredFixture = new Fixture();
        await File.AppendAllTextAsync(configuredFixture.PathName, $"""

            APP_CIPHER=aes-128-cbc
            APP_KEY={primaryKey}
            APP_PREVIOUS_KEYS={prevOne}, {prevTwo}
            """, Token);

        var options = SettingsStore.Load(configuredFixture.PathName);
        Assert.Equal("AES-128-CBC", options.Get<EncryptionOptions>().Cipher);
        Assert.Equal(primaryKey, options.Get<EncryptionOptions>().Key!.Reveal());
        Assert.Equal(2, options.Get<EncryptionOptions>().PreviousKeys.Count);
        Assert.Equal(prevOne, options.Get<EncryptionOptions>().PreviousKeys[0].Reveal());
        Assert.Equal(prevTwo, options.Get<EncryptionOptions>().PreviousKeys[1].Reveal());
        Assert.Equal("***", options.Display["APP_KEY"]);
        Assert.Equal("***", options.Display["APP_PREVIOUS_KEYS"]);

        var repo = new ConfigRepository(options);
        Assert.Equal("aes-128-cbc", repo.String("APP_CIPHER"));
        Assert.Equal(primaryKey, Assert.IsType<Framework.Support.Secret>(repo.Get("APP_KEY")).Reveal());
        var masked = repo.Masked();
        Assert.Equal("***", masked["APP_KEY"]);
        Assert.Equal("***", masked["APP_PREVIOUS_KEYS"]);
        Assert.False(repo.Has("app.key"));

        using var cbc256Fixture = new Fixture();
        await File.AppendAllTextAsync(cbc256Fixture.PathName, "\nAPP_CIPHER=AES-256-CBC\nAPP_KEY=" + Encrypter.GenerateFormattedKey("AES-256-CBC") + "\n", Token);
        Assert.Equal("AES-256-CBC", SettingsStore.Load(cbc256Fixture.PathName).Get<EncryptionOptions>().Cipher);
    }

    [Theory]
    [InlineData("APP_CIPHER=AES-192-GCM", "APP_CIPHER")]
    [InlineData("APP_KEY=not-a-valid-key!", "APP_KEY")]
    [InlineData("APP_KEY=base64:AAAAAAAAAAAAAAAAAAAAAA==", "APP_KEY")]
    [InlineData("APP_CIPHER=AES-128-GCM\nAPP_KEY=base64:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=", "APP_KEY")]
    [InlineData("APP_PREVIOUS_KEYS=not-valid!", "APP_PREVIOUS_KEYS")]
    [InlineData("APP_PREVIOUS_KEYS=base64:AAAAAAAAAAAAAAAAAAAAAA==", "APP_PREVIOUS_KEYS")]
    [InlineData("APP_PREVIOUS_KEYS=base64:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=,", "APP_PREVIOUS_KEYS")]
    public async Task RejectsInvalidEncryptionConfiguration(string extraLines, string expectedSetting)
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, "\n" + extraLines + "\n", Token);
        var error = Assert.Throws<InvalidDataException>(() => SettingsStore.Load(fixture.PathName).Get<EncryptionOptions>());
        Assert.Equal(expectedSetting, error.Message);
    }

    [Fact]
    public async Task ServiceProviderSupportsConfiguredKeysLocalFallbackAndProductionGuard()
    {
        Assert.Throws<ArgumentNullException>(() => new EncryptionServiceProvider().Register(null!));

        var oldKey = Encrypter.GenerateFormattedKey("AES-256-GCM");
        var newKey = Encrypter.GenerateFormattedKey("AES-256-GCM");
        using var configured = new Fixture();
        await File.AppendAllTextAsync(configured.PathName, $"\nAPP_KEY={newKey}\nAPP_PREVIOUS_KEYS={oldKey}\n", Token);

        var oldPayload = new Encrypter(Encrypter.ParseKey(oldKey)).EncryptString("rotated-value");
        using (var provider = BuildProvider(SettingsStore.Load(configured.PathName)))
        {
            var encrypter = provider.GetRequiredService<IEncrypter>();
            Assert.Equal("rotated-value", encrypter.DecryptString(oldPayload));
            Assert.Equal(2, encrypter.GetAllKeys().Count);
            Assert.Equal("fresh", encrypter.DecryptString(encrypter.EncryptString("fresh")));
        }

        using var localFixture = new Fixture();
        using (var localProvider = BuildProvider(SettingsStore.Load(localFixture.PathName)))
        {
            var first = localProvider.GetRequiredService<IEncrypter>();
            var second = localProvider.GetRequiredService<IEncrypter>();
            Assert.Same(first, second);
            Assert.Equal("ephemeral", second.DecryptString(first.EncryptString("ephemeral")));
        }

        using var testingFixture = new Fixture();
        var testingContent = (await File.ReadAllTextAsync(testingFixture.PathName, Token))
            .Replace("APP_ENV=local", "APP_ENV=testing", StringComparison.Ordinal);
        await File.WriteAllTextAsync(testingFixture.PathName, testingContent, Token);
        using (var testingProvider = BuildProvider(SettingsStore.Load(testingFixture.PathName)))
        {
            var encrypter = testingProvider.GetRequiredService<IEncrypter>();
            Assert.Equal("testing", encrypter.DecryptString(encrypter.EncryptString("testing")));
        }

        foreach (var env in new[] { "staging", "production" })
        {
            using var envFixture = new Fixture();
            var content = (await File.ReadAllTextAsync(envFixture.PathName, Token))
                .Replace("APP_ENV=local", $"APP_ENV={env}", StringComparison.Ordinal)
                .Replace("DB_PASSWORD=change-me", "DB_PASSWORD=strong-prod-password", StringComparison.Ordinal)
                .Replace("FILESYSTEM_KEY=change-me", "FILESYSTEM_KEY=" + new string('a', 64), StringComparison.Ordinal);
            await File.WriteAllTextAsync(envFixture.PathName, content, Token);
            using var provider = BuildProvider(SettingsStore.Load(envFixture.PathName));
            Assert.Throws<MissingAppKeyException>(() => provider.GetRequiredService<IEncrypter>());
        }
    }

    [Fact]
    public async Task WiresCryptIntoApplicationServicesAndBootstrapProviders()
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, "\nAPP_KEY=" + Encrypter.GenerateFormattedKey() + "\n", Token);
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = fixture.Root });
        FrameworkProviders.Register(builder.Services, SettingsStore.Load(fixture.PathName), Application.Configure(), []);
        using var host = builder.Build();
        await host.StartAsync(Token);

        using var scope = host.Services.CreateScope();
        await FrameworkProviders.BindAsync(scope.ServiceProvider, () =>
        {
            var crypt = ServiceScope.Services.Crypt;
            var encrypted = crypt.EncryptString("scoped-secret");
            Assert.Equal("scoped-secret", crypt.DecryptString(encrypted));
            return Task.CompletedTask;
        });

        await host.StopAsync(Token);
    }

    [Fact]
    public void EmitsTelemetrySpansAndMetricsWithoutLeakingSensitiveData()
    {
        const string secretPlaintext = "ultra-sensitive-plaintext-token-998877";
        var key = Encrypter.GenerateKey("AES-256-GCM");
        var keyBase64 = Convert.ToBase64String(key);

        using var probe = new TelemetryProbe(EncryptionTelemetry.SourceName);
        var encrypter = new Encrypter(key, "AES-256-GCM");
        var encrypted = encrypter.EncryptString(secretPlaintext);
        Assert.Equal(secretPlaintext, encrypter.DecryptString(encrypted));
        Assert.Throws<DecryptException>(() => encrypter.DecryptString("invalid-payload!"));
        Assert.Throws<DecryptException>(() => encrypter.Decrypt<int>(encrypter.EncryptString("not-an-int")));

        Assert.Contains(probe.Spans, span => span.DisplayName == "encryption.encrypt"
            && Equals(span.GetTagItem("encryption.operation"), "encrypt")
            && Equals(span.GetTagItem("encryption.cipher"), "AES-256-GCM"));
        Assert.Contains(probe.Spans, span => span.DisplayName == "encryption.decrypt"
            && span.Status == ActivityStatusCode.Error
            && Equals(span.GetTagItem("error.type"), typeof(DecryptException).FullName));
        Assert.Contains(probe.Measurements, item => item.Instrument == "encryption.operations"
            && item.Tags["encryption.operation"] == "encrypt"
            && item.Tags["encryption.cipher"] == "AES-256-GCM");
        Assert.Contains(probe.Measurements, item => item.Instrument == "encryption.operations"
            && item.Tags["encryption.operation"] == "decrypt"
            && item.Tags["encryption.cipher"] == "AES-256-GCM");
        Assert.Contains(probe.Measurements, item => item.Instrument == "encryption.errors"
            && item.Tags["encryption.operation"] == "decrypt"
            && item.Tags["error.type"] == nameof(DecryptException));

        probe.AssertNoneContain(secretPlaintext, encrypted, keyBase64);
    }

    private static ServiceProvider BuildProvider(SettingsStore options)
    {
        var services = new ServiceCollection();
        new ConfigurationServiceProvider(options).Register(services);
        new EncryptionServiceProvider().Register(services);
        return services.BuildServiceProvider();
    }

    private sealed class TelemetryProbe : IDisposable
    {
        private readonly ActivityListener spanListener;
        private readonly MeterListener metricListener;

        internal TelemetryProbe(string sourceName)
        {
            spanListener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == sourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = Spans.Enqueue,
            };
            ActivitySource.AddActivityListener(spanListener);

            metricListener = new MeterListener
            {
                InstrumentPublished = (instrument, listener) =>
                {
                    if (instrument.Meter.Name == sourceName)
                        listener.EnableMeasurementEvents(instrument);
                },
            };
            metricListener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
            {
                var captured = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var entry in tags)
                    captured[entry.Key] = entry.Value?.ToString() ?? string.Empty;
                Measurements.Enqueue((instrument.Name, captured));
            });
            metricListener.Start();
        }

        internal ConcurrentQueue<Activity> Spans { get; } = new();
        internal ConcurrentQueue<(string Instrument, Dictionary<string, string> Tags)> Measurements { get; } = new();

        internal void AssertNoneContain(params string[] forbidden)
        {
            foreach (var text in Spans.SelectMany(span => span.TagObjects).Select(tag => tag.Value?.ToString() ?? string.Empty)
                .Concat(Measurements.SelectMany(measurement => measurement.Tags.Values)))
            {
                foreach (var secret in forbidden)
                    Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
            }
        }

        public void Dispose()
        {
            metricListener.Dispose();
            spanListener.Dispose();
        }
    }
}
