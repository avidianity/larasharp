using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Cache.Contracts;
using StackExchange.Redis;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Cache.Drivers;

public sealed class RedisCache(IDatabase database) : ICacheDriver
{
    private const string Script = """
        local data, key, verb, value, ttl, expected, kind = KEYS[1], unpack(ARGV)
        local hash = kind == 'data'
        if verb == 'clear' then
            redis.call('UNLINK', data)
            return false
        end
        local function read()
            if hash then return redis.call('HGET', data, key) end
            return redis.call('GET', data)
        end
        local function remaining()
            if hash then return redis.call('HPTTL', data, 'FIELDS', 1, key)[1] end
            return redis.call('PTTL', data)
        end
        local current = read()
        if verb == 'add' and current then return false end
        if (verb == 'release' or verb == 'replace') and current ~= expected then return false end
        if verb == 'increment' and current then
            if hash then redis.call('HINCRBY', data, key, value)
            else redis.call('INCRBY', data, value) end
            return {read(), remaining()}
        end
        if verb == 'get' or verb == 'forget' or verb == 'release' then
            if not current then return false end
            local left = remaining()
            if verb ~= 'get' then
                if hash then redis.call('HDEL', data, key)
                else redis.call('UNLINK', data) end
            end
            return {current, left}
        end
        if ttl == '' then return false end
        if hash then
            redis.call('HSET', data, key, value)
            redis.call('HPEXPIRE', data, ttl, 'FIELDS', 1, key)
        else
            redis.call('SET', data, value, 'PX', ttl)
        end
        return {value, tonumber(ttl)}
        """;

    private static readonly byte[] ScriptHash = ComputeScriptHash();

    [SuppressMessage("Security", "CA5350:Do Not Use Weak Cryptographic Algorithms",
        Justification = "Redis EVALSHA requires SHA-1 script digests.")]
    private static byte[] ComputeScriptHash() => SHA1.HashData(Encoding.UTF8.GetBytes(Script));

    public StoreReach Reach => StoreReach.Everywhere;

    public async Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();
        operation.Validate();
        var key = operation.IsData
            ? $"framework:{{{operation.Scope}}}"
            : $"framework:{operation.Scope.Length}:{operation.Scope}:{operation.Key}";
        RedisValue lifetime = operation.Lifetime is { } ttl ? (long)ttl.TotalMilliseconds : (RedisValue)"";
        RedisValue[] values = [operation.Key, operation.Verb.Label(), operation.Value,
            lifetime, operation.Expected ?? "", operation.IsData ? "data" : "lease"];
        try
        {
            var raw = await EvaluateAsync([key], values).ConfigureAwait(false);
            if (raw.IsNull)
                return null;
            var pair = (RedisResult[])raw!;
            return new CacheEntry((string)pair[0]!, TimeSpan.FromMilliseconds((long)pair[1]));
        }
        catch (RedisServerException error) when (error.Message.Contains("not an integer", StringComparison.OrdinalIgnoreCase))
        {
            throw new FormatException(CacheOperation.InvalidCounter, error);
        }
        catch (RedisServerException error) when (error.Message.Contains("overflow", StringComparison.OrdinalIgnoreCase))
        {
            throw new OverflowException("Cache counter overflow.", error);
        }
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
