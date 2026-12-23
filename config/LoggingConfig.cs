using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class LoggingConfig
{
    internal static void Configure(ApplicationOptionsBuilder config, Env env)
    {
        var stack = env.List("LOG_STACK");
        config.Log = config.Log with
        {
            Channel = env.String("LOG_CHANNEL", config.Log.Channel),
            Stack = stack.Count > 0 ? stack : config.Log.Stack,
            DailyDays = env.Int("LOG_DAILY_DAYS", config.Log.DailyDays),
            DefaultLevel = env.Enum("LOG_LEVEL", config.Log.DefaultLevel),
            SlackWebhook = env.OptionalSecret("LOG_SLACK_WEBHOOK_URL") ?? config.Log.SlackWebhook,
        };
    }
}
