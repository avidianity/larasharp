using Larasharp.Framework.Configuration;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class OptionValidationTests
{
    [Theory]
    [InlineData("MAIL_HOST=bad/host", "MAIL_HOST")]
    [InlineData("MAIL_FROM_ADDRESS=invalid", "MAIL_FROM_ADDRESS")]
    [InlineData("MAIL_FROM_ADDRESS=Sender <sender@example.test>", "MAIL_FROM_ADDRESS")]
    [InlineData("MAIL_PASSWORD=example", "MAIL_USERNAME")]
    [InlineData("APP_ENV=staging\nMAIL_STARTTLS=false", "MAIL_STARTTLS")]
    public void RejectsInvalidSmtpSettings(string settings, string key)
    {
        using var fixture = new Fixture();
        var keyValue = new string('a', 64);
        File.AppendAllText(fixture.PathName,
            $"\nFILESYSTEM_KEY={keyValue}\nMAIL_HOST=localhost\nMAIL_FROM_ADDRESS=sender@example.test\n{settings}\n");
        Assert.Equal(key, Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(fixture.PathName)).Message);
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
        Assert.Equal(new SmtpOptions("localhost", 2525, false), options.Mail.Smtp);
        Assert.Equal("dev_local-1", options.Log.Channel);
    }

    [Theory]
    [InlineData("APP_ENV=preview")]
    [InlineData("FILESYSTEM_URL=http://example.test/files/")]
    [InlineData("FILESYSTEM_URL=https://example.test/files")]
    [InlineData("FILESYSTEM_KEY=short")]
    [InlineData("OTEL_ENABLED=yes")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT=/relative")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT=ftp://example.test")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT=https://user@example.test")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT=https://example.test/?key=value")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT=https://example.test/#fragment")]
    [InlineData("LOG_CHANNEL=bad/name")]
    [InlineData("LOG_STACK=daily,")]
    [InlineData("LOG_LEVEL=invalid")]
    [InlineData("DB_PORT=65536")]
    [InlineData("DB_PORT=invalid")]
    public void RejectsInvalidConfigurationAtLoad(string setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        using var fixture = new Fixture();
        File.AppendAllText(fixture.PathName, $"\n{setting}\n");
        var failure = Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(fixture.PathName));
        Assert.Equal(setting.Split('=', 2)[0], failure.Message);
    }

    [Theory]
    [InlineData("https://hooks.slack.com:8443/services/a/b/c")]
    [InlineData("https://hooks.slack.com/webhook/a/b/c")]
    [InlineData("https://hooks.slack.com/services/a/b")]
    [InlineData("https://hooks.slack.com/services/a/b/c/")]
    [InlineData("https://hooks.slack.com/services///x")]
    [InlineData("https://hooks.slack.com/services/a//c")]
    public void RejectsMalformedSlackWebhook(string address)
    {
        using var fixture = new Fixture();
        File.AppendAllText(fixture.PathName, $"\nLOG_SLACK_WEBHOOK_URL={address}\n");
        var error = Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(fixture.PathName));
        Assert.Equal("LOG_SLACK_WEBHOOK_URL", error.Message);
    }

    [Fact]
    public void EmptyOptionalChannelLevelFallsBackToGlobalLevel()
    {
        using var fixture = new Fixture();
        File.AppendAllText(fixture.PathName, "\nLOG_LEVEL=warning\nLOG_DAILY_LEVEL=\nLOG_STACK_LEVEL=\n");
        var options = ApplicationOptions.Load(fixture.PathName);
        Assert.Equal(Severity.Warning, options.Log.Levels["daily"]);
        Assert.Equal(Severity.Debug, options.Log.Levels["stack"]);
    }
}
