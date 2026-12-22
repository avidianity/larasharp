namespace Larasharp.Framework.Redis;

/// <summary>Helpers for Redis Cluster hash-tag safety.</summary>
public static class RedisHashTag
{
    public static string? Extract(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var open = key.IndexOf('{', StringComparison.Ordinal);
        if (open < 0)
            return null;
        var offset = key.AsSpan(open + 1).IndexOf('}');
        return offset > 0 ? key.Substring(open + 1, offset) : null;
    }

    public static string Wrap(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ThrowIfContainsBraces(key, nameof(key));
        return $"{{{key}}}";
    }

    public static string Tag(string key, string hashTag)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(hashTag);
        ThrowIfContainsBraces(hashTag, nameof(hashTag));
        return $"{{{hashTag}}}:{key}";
    }

    public static bool ShareSameTag(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        string? expected = null;
        var count = 0;
        foreach (var key in keys)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            var tag = Extract(key);
            if (tag is null)
                return false;
            if (expected is null)
                expected = tag;
            else if (!string.Equals(expected, tag, StringComparison.Ordinal))
                return false;
            count++;
        }

        return count > 0;
    }

    internal static string FormatLimiterKey(string prefix, string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var open = key.IndexOf('{', StringComparison.Ordinal);
        var close = key.IndexOf('}', StringComparison.Ordinal);
        if (open < 0 && close < 0)
            return $"{prefix}:{{{key}}}";

        if (HasSingleValidTag(key, open, close))
            return $"{prefix}:{key}";

        throw new ArgumentException("Redis limiter key contains invalid cluster hash-tag braces.", nameof(key));
    }

    private static bool HasSingleValidTag(string key, int firstOpen, int firstClose) =>
        firstOpen >= 0
        && firstClose > firstOpen + 1
        && key.AsSpan(firstOpen + 1).IndexOf('{') < 0
        && key.AsSpan(firstClose + 1).IndexOf('}') < 0;

    private static void ThrowIfContainsBraces(string value, string paramName)
    {
        if (value.Contains('{', StringComparison.Ordinal) || value.Contains('}', StringComparison.Ordinal))
            throw new ArgumentException("Redis cluster hash tag cannot contain '{' or '}' characters.", paramName);
    }
}
