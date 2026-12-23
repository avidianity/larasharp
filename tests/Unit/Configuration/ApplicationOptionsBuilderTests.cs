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

    [Fact]
    public void ProcessEnvironmentOverridesDotEnvAndSupportsFilelessContainerBoot()
    {
        using var fixture = new Fixture();
        var overridden = ApplicationOptions.Load(
            fixture.PathName,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["RATE_LIMIT_PER_MINUTE"] = "120",
                ["OTEL_ENABLED"] = "true",
                ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://127.0.0.1:4317",
            });
        Assert.Equal(120, overridden.RateLimits.PerMinute);
        Assert.True(overridden.Telemetry.Enabled);
        Assert.Equal(new Uri("http://127.0.0.1:4317"), overridden.Telemetry.Endpoint);

        var envOnly = ApplicationOptions.FromEnvironment(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["APP_NAME"] = "ContainerApp",
                ["APP_ENV"] = "production",
                ["APP_KEY"] = "base64:" + Convert.ToBase64String(new byte[32]),
                ["DB_HOST"] = "db.internal",
                ["DB_PORT"] = "5432",
                ["DB_DATABASE"] = "app",
                ["DB_USERNAME"] = "app",
                ["DB_PASSWORD"] = "container-pass",
                ["QUEUE_CONNECTION"] = "database",
                ["CACHE_STORE"] = "database",
                ["FILESYSTEM_DISK"] = "local",
                ["FILESYSTEM_URL"] = "https://cdn.example.test/files/",
                ["FILESYSTEM_KEY"] = new string('A', 64),
                ["LOG_CHANNEL"] = "stdout",
                ["LOG_STACK"] = "stdout",
                ["LOG_LEVEL"] = "info",
                ["LOG_DAILY_DAYS"] = "7",
                ["MAIL_MAILER"] = "log",
                ["RATE_LIMIT_PER_MINUTE"] = "60",
                ["OTEL_ENABLED"] = "false",
                ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://localhost:4317",
            });
        Assert.Equal("ContainerApp", envOnly.App.Name);
        Assert.True(envOnly.App.IsProduction);
        Assert.Equal("ContainerApp", envOnly.Display["APP_NAME"]);

        var overrideKey = "APP_LOCALE";
        var previous = Environment.GetEnvironmentVariable(overrideKey);
        Environment.SetEnvironmentVariable(overrideKey, "fr");
        try
        {
            var customized = ApplicationOptions.Load(fixture.PathName).Configure(config =>
            {
                Assert.Equal("fr", config.Env(overrideKey));
            });
            Assert.NotNull(customized);
        }
        finally
        {
            Environment.SetEnvironmentVariable(overrideKey, previous);
        }
    }
}
