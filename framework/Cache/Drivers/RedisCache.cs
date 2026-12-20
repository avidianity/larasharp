using Larasharp.Framework.Cache.Contracts;
using StackExchange.Redis;

namespace Larasharp.Framework.Cache.Drivers;

public sealed class RedisCache(IDatabase database) : ICacheDriver
{
    private const string Script = """
        local key, verb, value, now, expiry = unpack(ARGV)
        local data, times = KEYS[1], KEYS[2]
        if verb == 'clear' then
            redis.call('DEL', data, times)
            return false
        end
        local deadline = redis.call('HGET', times, key)
        local live = deadline and tonumber(deadline) > tonumber(now)
        local current = live and redis.call('HGET', data, key)
        if verb == 'get' then return current end
        if verb == 'add' and current then return false end
        if verb == 'release' and current ~= value then return false end
        if verb == 'release' or verb == 'forget' then
            redis.call('HDEL', data, key)
            redis.call('HDEL', times, key)
            return current
        end
        if verb == 'increment' and current then
            redis.call('HINCRBY', data, key, 1)
            return redis.call('HGET', data, key)
        end
        redis.call('HSET', data, key, value)
        redis.call('HSET', times, key, expiry)
        local ttl = tonumber(expiry) - tonumber(now)
        redis.call('HPEXPIRE', data, ttl, 'FIELDS', 1, key)
        redis.call('HPEXPIRE', times, ttl, 'FIELDS', 1, key)
        return value
        """;

    public async Task<string?> ExecuteAsync(CacheOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var prefix = "framework:{" + operation.Scope + "}:";
        var result = await database.ScriptEvaluateAsync(Script, [prefix + "values", prefix + "expiry"],
            [operation.Key, operation.Verb, operation.Value, operation.Now, operation.Until]).ConfigureAwait(false);
        return (string?)result;
    }
}
