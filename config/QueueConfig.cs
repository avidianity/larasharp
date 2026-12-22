using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class QueueConfig
{
    internal static void Configure(ApplicationOptionsBuilder config)
    {
        config.Queue = config.Queue with
        {
            Connection = config.Env("QUEUE_CONNECTION", config.Queue.Connection)!,
        };
    }
}
