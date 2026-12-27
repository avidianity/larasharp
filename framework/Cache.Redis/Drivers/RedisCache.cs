using Larasharp.Framework.Cache.Contracts;
using StackExchange.Redis;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Cache.Drivers;

public sealed class RedisCache(IDatabase database) : ICacheDriver
{
    private const string Script = """
        local key, verb, value, ttl, kind = unpack(ARGV)
        local data = KEYS[1]
        if verb == 'clear' then
            redis.call('UNLINK', data)
            return false
        end
        if kind == 'lease' then
            if verb == 'release' then
                if redis.call('GET', data) ~= value then return false end
                redis.call('UNLINK', data)
                return value
            end
            if not redis.call('SET', data, value, 'PX', ttl, 'NX') then return false end
            return value
        end
        local current = redis.call('HGET', data, key)
        if verb == 'get' then return current end
        if verb == 'add' and current then return false end
        if verb == 'forget' then
            redis.call('HDEL', data, key)
            return current
        end
        if verb == 'increment' and current then
            redis.call('HINCRBY', data, key, value)
            return redis.call('HGET', data, key)
        end
        redis.call('HSET', data, key, value)
        redis.call('HPEXPIRE', data, ttl, 'FIELDS', 1, key)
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

        var key = isLock
            ? $"framework:{operation.Scope.Length}:{operation.Scope}:{operation.Key}"
            : $"framework:{{{operation.Scope}}}";
        var kind = isLock ? "lease" : "data";
        RedisKey[] keys = [key];
        RedisValue[] values = [operation.Key, operation.Verb, operation.Value, operation.Until - operation.Now, kind];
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
