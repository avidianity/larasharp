namespace Larasharp.Framework.Configuration;

/// <summary>Nested Laravel-style configuration dictionary that flattens into dot-notation keys.</summary>
public sealed class ConfigMap : Dictionary<string, object?>
{
    private const int MaxDepth = 16;

    public ConfigMap() : base(StringComparer.OrdinalIgnoreCase)
    {
    }

    internal void Flatten(string prefix, Action<string, object?> visit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        ArgumentNullException.ThrowIfNull(visit);
        FlattenCore(this, prefix, 0, visit);
    }

    private static void FlattenCore(
        IReadOnlyDictionary<string, object?> map,
        string prefix,
        int depth,
        Action<string, object?> visit)
    {
        if (depth > MaxDepth)
            throw new InvalidOperationException($"Configuration nesting exceeded maximum depth of {MaxDepth} under '{prefix}'.");

        foreach (var (key, value) in map)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            var fullKey = $"{prefix}.{key}";
            if (value is IReadOnlyDictionary<string, object?> nested)
                FlattenCore(nested, fullKey, depth + 1, visit);
            else
                visit(fullKey, value);
        }
    }
}
