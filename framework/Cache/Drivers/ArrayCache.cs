using Larasharp.Framework.Cache.Contracts;
using System.Globalization;

namespace Larasharp.Framework.Cache.Drivers;

public sealed class ArrayCache : ICacheDriver
{
    private readonly Dictionary<(string Scope, string Key), CacheOperation> entries = [];

    public Task<string?> ExecuteAsync(CacheOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        lock (entries)
        {
            return Task.FromResult(Apply(operation));
        }
    }

    private string? Apply(CacheOperation operation)
    {
        var key = (operation.Scope, operation.Key);
        if (entries.TryGetValue(key, out var entry) && entry.Until <= operation.Now)
        {
            entries.Remove(key);
            entry = null;
        }

        switch (operation.Verb)
        {
            case "clear":
                foreach (var item in entries.Keys.Where(item => item.Scope == operation.Scope).ToArray())
                {
                    entries.Remove(item);
                }

                return null;
            case "get":
                return entry?.Value;
            case "release" when entry?.Value != operation.Value:
            case "add" when entry != null:
                return null;
            case "release":
            case "forget":
                entries.Remove(key);
                return entry?.Value;
            case "increment" when entry != null:
                var next = checked(long.Parse(entry.Value, CultureInfo.InvariantCulture) + 1);
                operation = entry with { Value = next.ToString(CultureInfo.InvariantCulture) };
                break;
            case "put":
            case "add":
            case "increment":
                break;
            default:
                throw new ArgumentException("Unknown cache operation.", nameof(operation));
        }

        entries[key] = operation;
        return operation.Value;
    }
}
