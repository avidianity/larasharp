using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Telemetry;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class OptionValidationTests
{
    [Theory]
    [InlineData("MAIL_HOST=bad/host", "MAIL_HOST must be a host name or an IP address.")]
    [InlineData("MAIL_FROM_ADDRESS=invalid", "MAIL_FROM_ADDRESS must be an email address without a name.")]
    [InlineData("MAIL_FROM_ADDRESS=Sender <sender@example.test>", "MAIL_FROM_ADDRESS must be an email address without a name.")]
    [InlineData("MAIL_PASSWORD=example", "MAIL_USERNAME is required.")]
    [InlineData("MAIL_PORT=many", "MAIL_PORT must be a whole number.")]
    [InlineData("MAIL_PORT=0", "MAIL_PORT must be between 1 and 65535.")]
    [InlineData("MAIL_STARTTLS=maybe", "MAIL_STARTTLS must be true or false.")]
    [InlineData("APP_ENV=staging\nMAIL_STARTTLS=false", "MAIL_STARTTLS must be true outside the environments local and testing.")]
    public void RejectsInvalidSmtpSettings(string settings, string message)
    {
        using var fixture = new Fixture();
        var keyValue = new string('a', 64);
        File.AppendAllText(fixture.PathName,
            $"\nFILESYSTEM_KEY={keyValue}\nMAIL_HOST=localhost\nMAIL_FROM_ADDRESS=sender@example.test\n{settings}\n");
        Assert.Equal(message, Assert.Throws<InvalidDataException>(() =>
            Mail.MailSettingsTests.Check(ApplicationOptions.Load(fixture.PathName))).Message);
    }

    [Theory]
    [InlineData("local")]
    [InlineData("testing")]
    public void AllowsAnonymousPlaintextSmtpForDevelopment(string environment)
    {
        using var fixture = new Fixture();
        File.AppendAllText(fixture.PathName, $"\nAPP_ENV={environment}\nMAIL_HOST=localhost\nMAIL_PORT=2525\n" +
            "MAIL_FROM_ADDRESS=sender@example.test\nMAIL_STARTTLS=false\nLOG_CHANNEL=dev_local-1\n");
        var options = ApplicationOptions.Load(fixture.PathName);
        Mail.MailSettingsTests.Check(options);
        Assert.Equal(new SmtpOptions("localhost", 2525, false), options.Settings.Get<MailSettings>().Smtp);
        Assert.Equal("dev_local-1", options.Settings.Get<LogOptions>().Channel);
    }

    [Theory]
    [InlineData("APP_ENV=preview")]
    public void RejectsInvalidConfigurationAtLoad(string setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        using var fixture = new Fixture();
        File.AppendAllText(fixture.PathName, $"\n{setting}\n");
        var failure = Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(fixture.PathName));
        Assert.Equal(setting.Split('=', 2)[0], failure.Message);
    }

    [Theory]
    [InlineData("DB_PORT=65536", "DB_PORT must be a number from 1 to 65535.")]
    [InlineData("DB_PORT=invalid", "DB_PORT must be a whole number.")]
    public void RejectsInvalidPostgresPort(string setting, string message)
    {
        using var fixture = new Fixture();
        File.AppendAllText(fixture.PathName, $"\n{setting}\n");
        var options = ApplicationOptions.Load(fixture.PathName);
        var failure = Assert.Throws<InvalidDataException>(() =>
        {
            var services = new ServiceCollection();
            var config = new ConfigurationServiceProvider(options);
            config.Register(services);
            new DatabaseServiceProvider().Register(services);
            new PostgresDatabaseServiceProvider().Register(services);
            using var provider = services.BuildServiceProvider();
            config.BootAsync(provider, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
        });
        Assert.Equal(message, failure.Message);
    }

    [Theory]
    [InlineData("OTEL_ENABLED=yes", "OTEL_ENABLED must be true or false.")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT=/relative", "OTEL_EXPORTER_OTLP_ENDPOINT must be an absolute URL.")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT=ftp://example.test", "OTEL_EXPORTER_OTLP_ENDPOINT must be an http or https URL without credentials, query string, or fragment.")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT=https://user@example.test", "OTEL_EXPORTER_OTLP_ENDPOINT must be an http or https URL without credentials, query string, or fragment.")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT=https://example.test/?key=value", "OTEL_EXPORTER_OTLP_ENDPOINT must be an http or https URL without credentials, query string, or fragment.")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT=https://example.test/#fragment", "OTEL_EXPORTER_OTLP_ENDPOINT must be an http or https URL without credentials, query string, or fragment.")]
    public void RejectsInvalidTelemetrySettings(string setting, string message) =>
        AssertSettingsError<TelemetryOptions>(setting, message);

    [Theory]
    [InlineData("LOG_CHANNEL=bad/name", "LOG_CHANNEL must be a valid channel name.")]
    [InlineData("LOG_STACK=daily,", "LOG_STACK must be a list of distinct channel names without 'stack'.")]
    [InlineData("LOG_LEVEL=invalid", "LOG_LEVEL must be one of: Emergency, Alert, Critical, Error, Warning, Notice, Info, Debug.")]
    public void RejectsInvalidLoggingSettings(string setting, string message) =>
        AssertSettingsError<LogOptions>(setting, message);

    [Theory]
    [InlineData("https://hooks.slack.com:8443/services/a/b/c")]
    [InlineData("https://hooks.slack.com/webhook/a/b/c")]
    [InlineData("https://hooks.slack.com/services/a/b")]
    [InlineData("https://hooks.slack.com/services/a/b/c/")]
    [InlineData("https://hooks.slack.com/services///x")]
    [InlineData("https://hooks.slack.com/services/a//c")]
    public void RejectsMalformedSlackWebhook(string address) =>
        AssertSettingsError<LogOptions>($"LOG_SLACK_WEBHOOK_URL={address}", "LOG_SLACK_WEBHOOK_URL must be a valid Slack incoming webhook URL.");

    internal static void AssertSettingsError<T>(string setting, string expectedMessage)
        where T : class, Larasharp.Framework.Configuration.Contracts.ISettings<T>
    {
        using var fixture = new Fixture();
        File.AppendAllText(fixture.PathName, $"\n{setting}\n");
        using var services = new ServiceCollection().BuildServiceProvider();
        var error = Assert.Throws<InvalidDataException>(() =>
            ApplicationOptions.Load(fixture.PathName).Settings.Get<T>().Check(services));
        Assert.Equal(expectedMessage, error.Message);
    }

    [Fact]
    public void EmptyOptionalChannelLevelFallsBackToGlobalLevel()
    {
        using var fixture = new Fixture();
        File.AppendAllText(fixture.PathName, "\nLOG_LEVEL=warning\nLOG_DAILY_LEVEL=\nLOG_STACK_LEVEL=\n");
        var log = ApplicationOptions.Load(fixture.PathName).Settings.Get<LogOptions>();
        Assert.Equal(Severity.Warning, log.Levels["daily"]);
        Assert.Equal(Severity.Debug, log.Levels["stack"]);
    }
}
