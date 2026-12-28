using Larasharp.Framework.Configuration;
using Larasharp.Framework.Queue;

namespace Larasharp.App.Config;

internal static class QueueConfig
{
    internal static void Configure(SettingsStore settings) =>
        settings.Change<QueueOptions>((queue, env) => queue with
        {
            Connection = env.String("QUEUE_CONNECTION", queue.Connection),
        });
}
