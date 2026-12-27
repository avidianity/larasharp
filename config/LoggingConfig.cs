using Larasharp.Framework.Configuration;
using Larasharp.Framework.Logging;

namespace Larasharp.App.Config;

internal static class LoggingConfig
{
    internal static void Configure(SettingsStore settings) =>
        settings.Change<LogOptions>((log, env) => log with
        {
            Channel = env.String("LOG_CHANNEL", log.Channel),
            Stack = env.List("LOG_STACK", log.Stack, keepEmpty: true),
            DailyDays = env.Int("LOG_DAILY_DAYS", log.DailyDays),
            DefaultLevel = env.Enum("LOG_LEVEL", log.DefaultLevel),
            SlackWebhook = env.OptionalSecret("LOG_SLACK_WEBHOOK_URL", log.SlackWebhook),
        });
}
