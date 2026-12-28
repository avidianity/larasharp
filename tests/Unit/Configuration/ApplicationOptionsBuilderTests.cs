using Larasharp.Framework.Authentication;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Redis;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Http;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Support;
using Larasharp.Framework.Telemetry;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class ApplicationOptionsBuilderTests
{
    [Fact]
    public void DriverSettingsMaskPastedConnectionStrings()
    {
        using var fixture = new Fixture();
        var options = ApplicationOptions.Load(fixture.PathName, new Dictionary<string, string>
        {
            ["CACHE_STORE"] = "localhost:6379,password=private,ssl=true",
        });
        _ = options.Settings.Get<CacheOptions>();
        Assert.Equal("***", options.Display["CACHE_STORE"]);
    }

    [Fact]
    public void ConfigureAppliesTypedOverridesAndSeedsMaskedServicesInRepository()
    {
        using var fixture = new Fixture();
        const string envKey = "LARASHARP_TEST_ENV";
        var baseline = ApplicationOptions.Load(fixture.PathName, new Dictionary<string, string> { [envKey] = "from-caller" });
        Assert.Same(baseline, baseline.Configure(null));

        var customized = baseline.Configure(config =>
        {
            Assert.Equal("Larasharp", config.Env("APP_NAME"));
            Assert.Equal("from-caller", config.Env(envKey));
            Assert.Equal("fallback", config.Env("LARASHARP_MISSING_ENV_KEY", "fallback"));

            config.App = config.App with { Timezone = "Asia/Manila", Locale = "en-PH" };
            config.Settings.Change<AuthOptions>((_, _) => new("jwt"));
            config.Settings.Change<CacheOptions>((_, _) => new("array"));
            config.Settings.Change<QueueOptions>((_, _) => new("sync"));
            config.Settings.Change<StorageOptions>((storage, _) => storage with { Disk = "local" });
            config.Settings.Change<MailSettings>((mail, _) => mail with { Mailer = "array", From = "ops@example.test" });
            config.Settings.Change<LogOptions>((log, _) => log with { Channel = "single", DailyDays = 7 });
            config.Settings.Change<RateLimitOptions>((_, _) => new RateLimitOptions(120));
            config.Settings.Change<TelemetryOptions>((_, _) => new TelemetryOptions(true, new Uri("http://localhost:4318")));
            config.Settings.Change<NotificationSettings>((_, _) => new NotificationSettings("array"));
            config.Settings.Change<RedisOptions>((_, _) => new(null));
            config.Settings.Change<AzureStorageOptions>((_, _) => new(null, "uploads"));
            config.SetService("stripe.public", "pk_test_123");
            config.SetService("stripe.secret", new Secret("sk_test_secret"));
            config.SetService("temp.key", "remove-me");
            config.SetService("temp.key", null);
        });

        Assert.Equal("Asia/Manila", customized.App.Timezone);
        Assert.Equal("en-PH", customized.App.Locale);
        Assert.Equal("jwt", customized.Settings.Get<AuthOptions>().Guard);
        Assert.Equal("array", customized.Settings.Get<MailSettings>().Mailer);
        Assert.Equal(120, customized.Settings.Get<RateLimitOptions>().PerMinute);
        Assert.True(customized.Settings.Get<TelemetryOptions>().Enabled);
        Assert.Equal("array", customized.Settings.Get<NotificationSettings>().Transport);
        Assert.Equal("uploads", customized.Settings.Get<AzureStorageOptions>().Container);
        Assert.False(customized.Services.ContainsKey("temp.key"));

        var repository = new ConfigRepository(customized);
        Assert.Equal("pk_test_123", repository.String("services.stripe.public"));
        Assert.Equal("sk_test_secret", repository.Secret("services.stripe.secret").Reveal());
        var masked = repository.Masked();
        Assert.Equal("pk_test_123", masked["services.stripe.public"]);
        Assert.Equal("***", masked["services.stripe.secret"]);
    }

    [Theory]
    [InlineData("http://insecure.example/files/")]
    [InlineData("https://secure.example/files")]
    public void CheckRejectsInvalidFilesystemOrigin(string address)
    {
        using var fixture = new Fixture();
        var configured = fixture.Config.Configure(config =>
            config.Settings.Change<StorageOptions>((storage, _) => storage with { Origin = new Uri(address) }));
        using var services = new ServiceCollection().BuildServiceProvider();
        Assert.Equal("FILESYSTEM_URL", Assert.Throws<InvalidDataException>(() =>
            configured.Settings.Get<StorageOptions>().Check(services)).Message);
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
        Assert.Equal(120, overridden.Settings.Get<RateLimitOptions>().PerMinute);
        Assert.True(overridden.Settings.Get<TelemetryOptions>().Enabled);
        Assert.Equal(new Uri("http://127.0.0.1:4317"), overridden.Settings.Get<TelemetryOptions>().Endpoint);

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
    }

    [Fact]
    public void NestedConfigMapsAndTypedEnvFlattenIntoConfigRepositoryWithMasking()
    {
        using var fixture = new Fixture();
        const string envKey = "LARASHARP_NESTED_PORT";
        var customized = ApplicationOptions.Load(fixture.PathName, new Dictionary<string, string> { [envKey] = "8443" }).Configure(config =>
        {
            var env = config.Vars;
            Assert.Equal(8443, env.Int(envKey, 8080));
            Assert.Equal(42, env.Int("LARASHARP_MISSING_INT", 42));
            Assert.True(env.Bool("LARASHARP_MISSING_BOOL", true));
            Assert.Empty(env.List("LARASHARP_MISSING_LIST"));
            Assert.Equal(Severity.Info, env.Enum("LARASHARP_MISSING_ENUM", Severity.Info));

            config.Section("services", new()
            {
                ["stripe"] = new ConfigMap
                {
                    ["public_key"] = "pk_live_123",
                    ["secret"] = new Secret("sk_live_hidden"),
                    ["webhook"] = new ConfigMap
                    {
                        ["secret"] = new Secret("whsec_hidden"),
                        ["tolerance_seconds"] = 300,
                    },
                },
            });

            config.Section("billing", new()
            {
                ["currency"] = "USD",
                ["tax"] = new ConfigMap
                {
                    ["enabled"] = true,
                    ["rate"] = 0.08,
                },
            });
        });

        var repo = new ConfigRepository(customized);
        Assert.Equal("pk_live_123", repo.String("services.stripe.public_key"));
        Assert.Equal("sk_live_hidden", repo.Secret("services.stripe.secret").Reveal());
        Assert.Equal("whsec_hidden", repo.Secret("services.stripe.webhook.secret").Reveal());
        Assert.Equal(300, repo.Integer("services.stripe.webhook.tolerance_seconds"));
        Assert.Equal("USD", repo.String("billing.currency"));
        Assert.True(repo.Boolean("billing.tax.enabled"));
        Assert.Equal(0.08, repo.Float("billing.tax.rate"));

        var stripeSection = repo.Section("services.stripe");
        Assert.Equal("pk_live_123", stripeSection["public_key"]);
        Assert.Equal(300, stripeSection["webhook.tolerance_seconds"]);

        var masked = repo.Masked();
        Assert.Equal("USD", masked["billing.currency"]);
        Assert.Equal("***", masked["services.stripe.public_key"]);
        Assert.Equal("***", masked["services.stripe.secret"]);
        Assert.Equal("***", masked["services.stripe.webhook.secret"]);

        // Built-in nested keys are also seeded automatically.
        Assert.Equal("local", customized.Settings.Get<StorageOptions>().Disk);
        Assert.False(repo.Has("cache.default"));
        Assert.False(repo.Has("cache.store"));
        Assert.False(repo.Has("queue.default"));
        Assert.False(repo.Has("queue.connection"));
        Assert.False(repo.Has("filesystems.default"));
        Assert.False(repo.Has("filesystem.disk"));
        Assert.False(repo.Has("database.default"));
    }
}
