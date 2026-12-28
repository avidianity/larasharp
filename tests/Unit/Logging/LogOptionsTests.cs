using Larasharp.Framework.Configuration;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit.Logging;

public sealed class LogOptionsTests
{
    [Theory]
    [InlineData("otel")]
    [InlineData("opentelemetry")]
    public void MissingTelemetryNamesThePackage(string channel)
    {
        var services = new ServiceCollection();
        services.AddSingleton(new SettingsStore(new Dictionary<string, string> { ["LOG_CHANNEL"] = channel }));
        new LoggingServiceProvider().Register(services);
        using var provider = services.BuildServiceProvider();
        var error = Assert.Throws<InvalidDataException>(() => provider.GetRequiredService<LogOptions>().Check(provider));
        Assert.Equal($"LOG_CHANNEL={channel} needs package Larasharp.Telemetry.", error.Message);
    }

    [Fact]
    public void ReadsDefaultsAndChecksValidConfiguration()
    {
        var store = new SettingsStore(new Dictionary<string, string>());
        var log = store.Get<LogOptions>();
        Assert.Equal("stack", log.Channel);
        Assert.Equal(["daily"], log.Stack);
        Assert.Equal(14, log.DailyDays);
        Assert.Equal(Severity.Info, log.DefaultLevel);
        Assert.Null(log.SlackWebhook);

        var services = new ServiceCollection();
        services.AddSingleton(store);
        new LoggingServiceProvider().Register(services);
        using var provider = services.BuildServiceProvider();
        log.Check(provider);
    }

    [Fact]
    public void RejectsMissingOrOutOfRangeValuesAndMasksWebhookInDisplay()
    {
        var store = new SettingsStore(new Dictionary<string, string>
        {
            ["LOG_SLACK_WEBHOOK_URL"] = "https://hooks.slack.com/services/T000/B000/topsecret",
        });
        var log = store.Get<LogOptions>();
        Assert.Equal("***", store.SectionDisplay("logging")!["LOG_SLACK_WEBHOOK_URL"]);

        using var services = new ServiceCollection().BuildServiceProvider();
        Assert.Equal("LOG_CHANNEL is required.",
            Assert.Throws<InvalidDataException>(() => (log with { Channel = "" }).Check(services)).Message);
        Assert.Equal("LOG_STACK is required.",
            Assert.Throws<InvalidDataException>(() => (log with { Channel = "stack", Stack = [] }).Check(services)).Message);
        Assert.Equal("LOG_DAILY_DAYS must be between 1 and 36500.",
            Assert.Throws<InvalidDataException>(() => (log with { DailyDays = 0 }).Check(services)).Message);
        Assert.Equal("LOG_DAILY_DAYS must be between 1 and 36500.",
            Assert.Throws<InvalidDataException>(() => (log with { DailyDays = 36501 }).Check(services)).Message);
        Assert.Equal("LOG_SLACK_WEBHOOK_URL is required.",
            Assert.Throws<InvalidDataException>(() => (log with { Channel = "slack", SlackWebhook = new Secret("") }).Check(services)).Message);
    }

    [Fact]
    public void ReportsUnregisteredLogChannelsDuringCheck()
    {
        var store = new SettingsStore(new Dictionary<string, string> { ["LOG_CHANNEL"] = "missing" });
        var services = new ServiceCollection();
        services.AddSingleton(store);
        new LoggingServiceProvider().Register(services);
        using var provider = services.BuildServiceProvider();

        Assert.Equal("LOG_CHANNEL names a driver that no installed package registers. Registered: daily, null, single, slack, stack, stderr, stdout.",
            Assert.Throws<InvalidDataException>(() => provider.GetRequiredService<LogOptions>().Check(provider)).Message);
    }
}
