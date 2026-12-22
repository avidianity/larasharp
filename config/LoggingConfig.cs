using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class LoggingConfig
{
    internal static void Configure(ApplicationOptionsBuilder config)
    {
        config.Log = config.Log with
        {
            Channel = config.Env("LOG_CHANNEL", config.Log.Channel)!,
            DailyDays = config.Log.DailyDays,
        };
    }
}
