using Larasharp.Framework.Cache.Contracts;
using StackExchange.Redis;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Cache.Drivers;

public sealed class RedisCache(IDatabase database) : ICacheDriver
{
    private const string Script = """
        local key, verb, value, now, expiry = unpack(ARGV)
        local data, times = KEYS[1], KEYS[2]
        if verb == 'clear' then
            redis.call('UNLINK', data, times)
            return false
        end
        local ttl = tonumber(expiry) - tonumber(now)
        if ARGV[6] == 'lease' then
            if verb == 'release' then
                if redis.call('HGET', data, key) ~= value then return false end
                redis.call('HDEL', data, key)
                redis.call('HDEL', times, key)
                return value
            end
            if redis.call('HSETNX', data, key, value) == 0 then return false end
            redis.call('HPEXPIRE', data, ttl, 'FIELDS', 1, key)
            return value
        end
        local deadline = redis.call('HGET', times, key)
        local live = deadline and tonumber(deadline) > tonumber(now)
        local current = live and redis.call('HGET', data, key)
        if verb == 'get' then return current end
        if verb == 'add' and current then return false end
        if verb == 'forget' then
            redis.call('HDEL', data, key)
            redis.call('HDEL', times, key)
            return current
        end
        if verb == 'increment' and current then
            redis.call('HINCRBY', data, key, value)
            return redis.call('HGET', data, key)
        end
        redis.call('HSET', data, key, value)
        redis.call('HSET', times, key, expiry)
        redis.call('HPEXPIRE', data, ttl, 'FIELDS', 1, key)
        redis.call('HPEXPIRE', times, ttl, 'FIELDS', 1, key)
        return value
        """;

    private static readonly byte[] ScriptHash = ComputeScriptHash();

    [SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms",
        Justification = "Redis EVALSHA requires SHA-1 script digests.")]
    private static byte[] ComputeScriptHash() => SHA1.HashData(Encoding.UTF8.GetBytes(Script));

    public async Task<string?> ExecuteAsync(CacheOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var isLock = operation.Scope.StartsWith("locks:", StringComparison.Ordinal);
        ValidateVerb(operation, isLock);

        var prefix = "framework:{" + operation.Scope + "}:";
        var kind = isLock ? "lease" : "data";
        RedisKey[] keys = [prefix + "values", prefix + "expiry"];
        RedisValue[] values = [operation.Key, operation.Verb, operation.Value, operation.Now, operation.Until, kind];
        return (string?)await EvaluateAsync(keys, values).ConfigureAwait(false);
    }

    private static void ValidateVerb(CacheOperation operation, bool isLock)
    {
        var valid = isLock
            ? operation.Verb is "add" or "release"
            : operation.Verb is "put" or "add" or "increment" or "get" or "forget" or "clear";
        if (!valid)
            throw new ArgumentException("Unknown cache operation.", nameof(operation));
    }

    private async Task<RedisResult> EvaluateAsync(RedisKey[] keys, RedisValue[] values)
    {
        try
        {
            return await database.ScriptEvaluateAsync(ScriptHash, keys, values).ConfigureAwait(false);
        }
        catch (RedisServerException ex) when (ex.Message.StartsWith("NOSCRIPT", StringComparison.Ordinal))
        {
            return await database.ScriptEvaluateAsync(Script, keys, values).ConfigureAwait(false);
        }
    }
}
