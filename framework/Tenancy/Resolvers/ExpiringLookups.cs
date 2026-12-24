namespace Larasharp.Framework.Tenancy.Resolvers;

/// <summary>Remembers a limited number of lookups for the same time each. The oldest one leaves first. Not thread-safe.</summary>
internal sealed class ExpiringLookups(int capacity, TimeSpan lifetime, TimeProvider time)
{
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly Queue<Entry> byAge = new();

    internal int Count => entries.Count;

    internal bool TryGet(string key, out Tenant? tenant)
    {
        RemoveExpired();
        var found = entries.TryGetValue(key, out var entry);
        tenant = entry?.Tenant;
        return found;
    }

    internal void Add(string key, Tenant? tenant)
    {
        RemoveExpired();
        while (byAge.Count >= capacity)
            Remove();
        var entry = new Entry(key, tenant, time.GetTimestamp());
        entries[key] = entry;
        byAge.Enqueue(entry);
    }

    private void RemoveExpired()
    {
        while (byAge.TryPeek(out var oldest) && time.GetElapsedTime(oldest.AddedAt) >= lifetime)
            Remove();
    }

    private void Remove()
    {
        var oldest = byAge.Dequeue();
        if (entries.TryGetValue(oldest.Key, out var current) && ReferenceEquals(current, oldest))
            entries.Remove(oldest.Key);
    }

    private sealed record Entry(string Key, Tenant? Tenant, long AddedAt);
}
