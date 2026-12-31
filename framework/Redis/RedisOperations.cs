using StackExchange.Redis;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Redis;

public static class RedisOperations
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
            else
                redis.call('INCRBY', data, value)
                if remaining() < 0 then redis.call('PEXPIRE', data, ttl) end
            end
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

    public static async Task<RedisEntry?> ExecuteAsync(IDatabase database, string scope, string field, string verb,
        string value, TimeSpan? duration, string? expected = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(scope);
        var hash = scope.StartsWith("data:", StringComparison.Ordinal);
        var key = hash
            ? $"framework:{{{scope}}}"
            : $"framework:{scope.Length}:{scope}:{field}";
        RedisValue lifetime = duration is { } ttl
            ? (ttl <= TimeSpan.Zero ? 0L : (long)Math.Ceiling(ttl.TotalMilliseconds))
            : (RedisValue)"";
        RedisValue[] values = [field, verb, value,
            lifetime, expected ?? "", hash ? "data" : "lease"];
        try
        {
            var raw = await EvaluateAsync(database, [key], values).ConfigureAwait(false);
            if (raw.IsNull)
                return null;
            var pair = (RedisResult[])raw!;
            return new RedisEntry((string)pair[0]!, TimeSpan.FromMilliseconds((long)pair[1]));
        }
        catch (RedisServerException error) when (error.Message.Contains("overflow", StringComparison.OrdinalIgnoreCase))
        {
            throw new OverflowException("Cache counter overflow.", error);
        }
    }

    private static async Task<RedisResult> EvaluateAsync(IDatabase database, RedisKey[] keys, RedisValue[] values)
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
