using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;

namespace Larasharp.Framework.Queue;

/// <summary>Dispatch and reservation defaults for the Redis queue.</summary>
public sealed record RedisQueueOptions(QueueDefaults Defaults) : ISettings<RedisQueueOptions>
{
    public static string Section => "queue.redis";

    public static RedisQueueOptions Read(Env env) => new(QueueDefaults.Read(env, "REDIS"));

    public void Check(IServiceProvider services) => Defaults.Check("REDIS");
}
