using StackExchange.Redis;

namespace Larasharp.Framework.Redis;

/// <summary>Checks the arguments of Redis commands and maps their replies.</summary>
internal static class RedisCommands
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
