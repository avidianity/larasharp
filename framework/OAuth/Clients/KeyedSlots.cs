namespace Larasharp.Framework.OAuth.Clients;

/// <summary>Limits how much work runs at the same time for each key. Unused keys take no memory.</summary>
internal sealed class KeyedSlots(int limit)
{
    private readonly Dictionary<string, (SemaphoreSlim Slots, int Users)> keys = new(StringComparer.Ordinal);
    private readonly Lock gate = new();

    /// <summary>Runs work in a free slot of the key, or returns null when none becomes free in time.</summary>
    internal async Task<T?> RunAsync<T>(string key, TimeSpan patience, Func<Task<T?>> work, CancellationToken cancellationToken)
        where T : class
    {
        var slots = Join(key);
        try
        {
            if (!await slots.WaitAsync(patience, cancellationToken).ConfigureAwait(false))
                return null;
            try
            {
                return await work().ConfigureAwait(false);
            }
            finally
            {
                slots.Release();
            }
        }
        finally
        {
            Leave(key);
        }
    }

    private SemaphoreSlim Join(string key)
    {
        lock (gate)
        {
            var entry = keys.TryGetValue(key, out var found) ? found : (Slots: new SemaphoreSlim(limit), Users: 0);
            keys[key] = (entry.Slots, entry.Users + 1);
            return entry.Slots;
        }
    }

    private void Leave(string key)
    {
        lock (gate)
        {
            var (slots, users) = keys[key];
            if (users > 1)
            {
                keys[key] = (slots, users - 1);
                return;
            }

            keys.Remove(key);
            slots.Dispose();
        }
    }
}
