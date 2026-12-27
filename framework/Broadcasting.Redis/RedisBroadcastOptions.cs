using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Redis.Contracts;

namespace Larasharp.Framework.Broadcasting;

/// <summary>Redis pub/sub broadcasting connection and prefix settings.</summary>
public sealed record RedisBroadcastOptions(string Connection = "default", string Prefix = "") : ISettings<RedisBroadcastOptions>
{
    /// <inheritdoc />
    public static string Section => "broadcasting.redis";

    /// <inheritdoc />
    public static RedisBroadcastOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new(
            env.String("BROADCAST_REDIS_CONNECTION", "default"),
            env.String("BROADCAST_REDIS_PREFIX", ""));
    }

    /// <summary>Checks that Redis is configured when the Redis broadcast driver is selected.</summary>
    public void Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.GetService<BroadcastOptions>()?.Default == "redis"
            && services.GetService<IRedisConnection>() is null
            && services.GetService<IRedisManager>() is null)
        {
            throw SettingsError.Missing("REDIS_CONNECTION");
        }
    }
}
