using System.Text.Json;

namespace Larasharp.Framework.Context;

internal sealed class ContextBucket
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, object?> items;

    public ContextBucket()
        : this(new Dictionary<string, object?>(StringComparer.Ordinal))
    {
    }

    private ContextBucket(Dictionary<string, object?> items)
    {
        this.items = items;
    }

    public bool IsEmpty
    {
        get
        {
            lock (gate)
                return items.Count == 0;
        }
    }

    public void Add(string key, object? value)
    {
        var validKey = ContextValues.ValidateKey(key);
        lock (gate)
            items[validKey] = value;
    }

    public void AddRange(IEnumerable<KeyValuePair<string, object?>> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var validated = new List<KeyValuePair<string, object?>>();
        foreach (var pair in values)
            validated.Add(new KeyValuePair<string, object?>(ContextValues.ValidateKey(pair.Key), pair.Value));
        lock (gate)
        {
            foreach (var pair in validated)
                items[pair.Key] = pair.Value;
        }
    }

    public void AddIf(string key, object? value)
    {
        var validKey = ContextValues.ValidateKey(key);
        lock (gate)
            items.TryAdd(validKey, value);
    }

    public void Push(string key, object?[] values)
    {
        var validKey = ContextValues.ValidateKey(key);
        ArgumentNullException.ThrowIfNull(values);
        lock (gate)
        {
            if (!items.TryGetValue(validKey, out var existing))
            {
                var stack = new List<object?>(values.Length);
                stack.AddRange(values);
                items[validKey] = stack;
                return;
            }
            if (existing is not List<object?> list)
                throw new InvalidOperationException($"Cannot push onto non-stack context key '{validKey}'.");
            list.AddRange(values);
        }
    }

    public object? Pop(string key)
    {
        var validKey = ContextValues.ValidateKey(key);
        lock (gate)
        {
            if (!items.TryGetValue(validKey, out var existing) || existing is not List<object?> list || list.Count == 0)
                return null;
            var value = list[^1];
            list.RemoveAt(list.Count - 1);
            return value;
        }
    }

    public bool StackContains(string key, object? value)
    {
        var validKey = ContextValues.ValidateKey(key);
        lock (gate)
        {
            if (!items.TryGetValue(validKey, out var existing) || existing is not List<object?> list)
                return false;
            foreach (var item in list)
            {
                if (ContextValues.AreEqual(item, value))
                    return true;
            }
            return false;
        }
    }

    public long Increment(string key, long amount)
    {
        var validKey = ContextValues.ValidateKey(key);
        lock (gate)
        {
            var current = items.TryGetValue(validKey, out var existing) && existing is not null
                ? ContextValues.ToInt64(existing, validKey)
                : 0L;
            var updated = checked(current + amount);
            items[validKey] = updated;
            return updated;
        }
    }

    public object? Get(string key, object? defaultValue)
    {
        var validKey = ContextValues.ValidateKey(key);
        lock (gate)
            return items.TryGetValue(validKey, out var value) ? ContextValues.Expose(value) : defaultValue;
    }

    public T Get<T>(string key, T defaultValue)
    {
        var validKey = ContextValues.ValidateKey(key);
        object? value;
        lock (gate)
        {
            if (!items.TryGetValue(validKey, out value))
                return defaultValue;
            value = ContextValues.Expose(value);
        }
        return ContextValues.Convert(value, defaultValue);
    }

    public IReadOnlyDictionary<string, object?> Only(string[] keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        lock (gate)
        {
            foreach (var key in keys)
            {
                var validKey = ContextValues.ValidateKey(key);
                if (items.TryGetValue(validKey, out var value))
                    result[validKey] = ContextValues.Expose(value);
            }
        }
        return result;
    }

    public IReadOnlyDictionary<string, object?> Except(string[] keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var excluded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in keys)
            excluded.Add(ContextValues.ValidateKey(key));
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        lock (gate)
        {
            foreach (var pair in items)
            {
                if (!excluded.Contains(pair.Key))
                    result[pair.Key] = ContextValues.Expose(pair.Value);
            }
        }
        return result;
    }

    public object? Pull(string key, object? defaultValue)
    {
        var validKey = ContextValues.ValidateKey(key);
        lock (gate)
            return items.Remove(validKey, out var value) ? ContextValues.Expose(value) : defaultValue;
    }

    public bool Has(string key)
    {
        var validKey = ContextValues.ValidateKey(key);
        lock (gate)
            return items.ContainsKey(validKey);
    }

    public void Forget(string[] keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        lock (gate)
        {
            foreach (var key in keys)
                items.Remove(ContextValues.ValidateKey(key));
        }
    }

    public IReadOnlyDictionary<string, object?> All()
    {
        lock (gate)
        {
            var copy = new Dictionary<string, object?>(items.Count, StringComparer.Ordinal);
            foreach (var pair in items)
                copy[pair.Key] = ContextValues.Expose(pair.Value);
            return copy;
        }
    }

    public void Clear()
    {
        lock (gate)
            items.Clear();
    }

    public ContextBucket Clone()
    {
        lock (gate)
        {
            var copy = new Dictionary<string, object?>(items.Count, StringComparer.Ordinal);
            foreach (var pair in items)
                copy[pair.Key] = ContextValues.CloneStored(pair.Value);
            return new ContextBucket(copy);
        }
    }

    public Dictionary<string, JsonElement> ToJsonDictionary()
    {
        lock (gate)
        {
            var serialized = new Dictionary<string, JsonElement>(items.Count, StringComparer.Ordinal);
            foreach (var pair in items)
                serialized[pair.Key] = ContextValues.Serialize(pair.Value);
            return serialized;
        }
    }

    public void ReplaceFromJson(IReadOnlyDictionary<string, JsonElement> entries)
    {
        var decoded = new Dictionary<string, object?>(entries.Count, StringComparer.Ordinal);
        foreach (var pair in entries)
            decoded[ContextValues.ValidateKey(pair.Key)] = ContextValues.Deserialize(pair.Value);
        lock (gate)
        {
            items.Clear();
            foreach (var pair in decoded)
                items[pair.Key] = pair.Value;
        }
    }
}
