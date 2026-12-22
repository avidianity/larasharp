using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class ApplicationOptionsBuilderTests
{
    [Fact]
    public void ConfigureAppliesTypedOverridesAndSeedsMaskedServicesInRepository()
    {
        using var fixture = new Fixture();
        var baseline = ApplicationOptions.Load(fixture.PathName);
        Assert.Same(baseline, baseline.Configure(null));

        var envKey = "LARASHARP_TEST_ENV_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(envKey, "from-process");
        try
        {
            var customized = baseline.Configure(config =>
            {
                Assert.Equal("Larasharp", config.Env("APP_NAME"));
                Assert.Equal("from-process", config.Env(envKey));
                Assert.Equal("fallback", config.Env("LARASHARP_MISSING_ENV_KEY", "fallback"));

                config.App = config.App with { Timezone = "Asia/Manila", Locale = "en-PH" };
                config.Auth = new AuthOptions("jwt");
                config.Cache = new CacheOptions("array");
                config.Queue = new QueueOptions("sync");
                config.Storage = new StorageOptions("local");
                config.Mail = config.Mail with { Mailer = "array", From = "ops@example.test" };
                config.Log = config.Log with { Channel = "single", DailyDays = 7 };
                config.RateLimits = new RateLimitOptions(120);
                config.Telemetry = new TelemetryOptions(true, new Uri("http://localhost:4318"));
                config.NotificationTransport = "array";
                config.RedisConnection = null;
                config.AzureConnection = null;
                config.AzureContainer = "uploads";
                config.SetService("stripe.public", "pk_test_123");
                config.SetService("stripe.secret", new Secret("sk_test_secret"));
                config.SetService("temp.key", "remove-me");
                config.SetService("temp.key", null);
            });

            Assert.Equal("Asia/Manila", customized.App.Timezone);
            Assert.Equal("en-PH", customized.App.Locale);
            Assert.Equal("jwt", customized.Auth.Default);
            Assert.Equal("array", customized.Mail.Mailer);
            Assert.Equal(120, customized.RateLimits.PerMinute);
            Assert.True(customized.Telemetry.Enabled);
            Assert.Equal("uploads", customized.AzureContainer);
            Assert.False(customized.Services.ContainsKey("temp.key"));

            var repository = new ConfigRepository(customized);
            Assert.Equal("pk_test_123", repository.String("services.stripe.public"));
            Assert.Equal("sk_test_secret", repository.Secret("services.stripe.secret").Reveal());
            var masked = repository.Masked();
            Assert.Equal("pk_test_123", masked["services.stripe.public"]);
            Assert.Equal("***", masked["services.stripe.secret"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(envKey, null);
        }
    }

    [Fact]
    public void ConfigureRejectsInvalidFilesystemOrigin()
    {
        using var fixture = new Fixture();
        var baseline = ApplicationOptions.Load(fixture.PathName);
        Assert.Throws<InvalidDataException>(() => baseline.Configure(config =>
            config.FileOrigin = new Uri("http://insecure.example/files/")));
        Assert.Throws<InvalidDataException>(() => baseline.Configure(config =>
            config.FileOrigin = new Uri("https://secure.example/files")));
    }
}
