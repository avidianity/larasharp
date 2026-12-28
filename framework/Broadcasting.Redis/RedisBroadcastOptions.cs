using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Redis;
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
        if (services.GetService<BroadcastOptions>()?.Default != "redis")
            return;
        if (services.GetService<RedisOptions>() is { Connection.IsEmpty: false } options)
        {
            options.RequireConnection();
            return;
        }
        var registered = services.GetRequiredService<IServiceProviderIsService>();
        if (!registered.IsService(typeof(IRedisConnection)) && !registered.IsService(typeof(IRedisManager)))
            throw SettingsError.Missing("REDIS_CONNECTION");
    }
}
