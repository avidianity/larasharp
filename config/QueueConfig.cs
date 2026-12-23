using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class QueueConfig
{
    internal static void Configure(ApplicationOptionsBuilder config, Env env)
    {
        config.Queue = new QueueOptions(
            Connection: env.String("QUEUE_CONNECTION", config.Queue.Connection));

        config.Section("queue", new()
        {
            ["default"] = config.Queue.Connection,
            ["connections"] = new ConfigMap
            {
                ["sync"] = new ConfigMap { ["driver"] = "sync" },
                ["database"] = new ConfigMap { ["driver"] = "database", ["table"] = "framework.jobs" },
                ["redis"] = new ConfigMap { ["driver"] = "redis", ["connection"] = config.RedisConnection },
            },
        });
    }
}
