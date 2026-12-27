using Larasharp.App.Config;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Logging;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

/// <summary>Verifies that the configuration file of a new application keeps every logging setting.</summary>
public sealed class StarterLoggingConfigTests
{
    [Fact]
    public void KeepsEveryLoggingSetting()
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["LOG_CHANNEL"] = "stack",
            ["LOG_STACK"] = "daily,slack",
            ["LOG_DAILY_DAYS"] = "30",
            ["LOG_LEVEL"] = "warning",
            ["LOG_DAILY_LEVEL"] = "error",
            ["LOG_SLACK_WEBHOOK_URL"] = "https://hooks.slack.com/services/T000/B000/secret",
        };
        var source = new SettingsStore(environment).Get<LogOptions>();
        var configured = new SettingsStore(environment);
        LoggingConfig.Configure(configured);
        var actual = configured.Get<LogOptions>();

        Assert.NotSame(source, actual);
        Assert.Equivalent(source, actual, strict: true);
        Assert.Equal(source.SlackWebhook?.Reveal(), actual.SlackWebhook?.Reveal());
        Assert.Equal(Severity.Error, actual.LevelFor("daily"));
    }
}
