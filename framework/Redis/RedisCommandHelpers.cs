using StackExchange.Redis;

namespace Larasharp.Framework.Redis;

internal static class RedisCommandHelpers
{
    internal static RedisKey[] ValidateKeys(IReadOnlyList<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var result = new RedisKey[keys.Count];
        for (var i = 0; i < keys.Count; i++)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(keys[i]);
            result[i] = keys[i];
        }

        return result;
    }

    internal static string[] CollectDistinctNonEmpty(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var distinct = new List<string>();
        foreach (var value in values)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            if (seen.Add(value))
                distinct.Add(value);
        }

        return [.. distinct];
    }

    internal static (string[] DistinctKeys, RedisKey[] RedisKeys) ValidateDistinctKeys(IEnumerable<string> keys)
    {
        var distinct = CollectDistinctNonEmpty(keys);
        var redisKeys = new RedisKey[distinct.Length];
        for (var i = 0; i < distinct.Length; i++)
            redisKeys[i] = distinct[i];

        return (distinct, redisKeys);
    }

    internal static KeyValuePair<RedisKey, RedisValue>[] ValidateKeyValues(IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var pairs = new KeyValuePair<RedisKey, RedisValue>[values.Count];
        var index = 0;
        foreach (var pair in values)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(pair.Key);
            ArgumentNullException.ThrowIfNull(pair.Value);
            pairs[index++] = new KeyValuePair<RedisKey, RedisValue>(pair.Key, pair.Value);
        }

        return pairs;
    }

    internal static byte[] ParseSha1(string sha1)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sha1);
        if (sha1.Length != 40)
            throw new ArgumentException("SHA-1 hash must be a 40-character hexadecimal string.", nameof(sha1));
        try
        {
            return Convert.FromHexString(sha1);
        }
        catch (FormatException ex)
        {
            throw new ArgumentException("SHA-1 hash must be a 40-character hexadecimal string.", nameof(sha1), ex);
        }
    }

    internal static Dictionary<string, string?> MapValues(string[] keys, RedisValue[] values)
    {
        var result = new Dictionary<string, string?>(keys.Length, StringComparer.Ordinal);
        for (var i = 0; i < keys.Length; i++)
            result[keys[i]] = values[i].IsNull ? null : values[i].ToString();
        return result;
    }

    internal static Dictionary<string, string> MapHashEntries(HashEntry[] entries)
    {
        var result = new Dictionary<string, string>(entries.Length, StringComparer.Ordinal);
        foreach (var entry in entries)
            result[entry.Name.ToString()] = entry.Value.ToString();
        return result;
    }
}
