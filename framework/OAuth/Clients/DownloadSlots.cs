namespace Larasharp.Framework.OAuth.Clients;

/// <summary>Limits concurrent downloads for each host and in total, so one slow host cannot use every slot.</summary>
internal sealed class DownloadSlots(int perHost, int total) : IDisposable
{
    private readonly Dictionary<string, (SemaphoreSlim Slots, int Users)> hosts = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim all = new(total);
    private readonly Lock gate = new();

    /// <summary>Runs work in a free slot, or returns null when none becomes free in time.</summary>
    /// <remarks>A caller first waits for its host, so it never holds a shared slot while it waits.</remarks>
    internal async Task<T?> RunAsync<T>(string host, TimeSpan patience, Func<Task<T?>> work, CancellationToken cancellationToken)
        where T : class
    {
        var slots = Join(host);
        try
        {
            return await WithinAsync(slots, patience, () => WithinAsync(all, patience, work, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Leave(host);
        }
    }

    public void Dispose() => all.Dispose();

    private static async Task<T?> WithinAsync<T>(SemaphoreSlim slots, TimeSpan patience, Func<Task<T?>> work, CancellationToken cancellationToken)
        where T : class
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

    private SemaphoreSlim Join(string host)
    {
        lock (gate)
        {
            var entry = hosts.TryGetValue(host, out var found) ? found : (Slots: new SemaphoreSlim(perHost), Users: 0);
            hosts[host] = (entry.Slots, entry.Users + 1);
            return entry.Slots;
        }
    }

    private void Leave(string host)
    {
        lock (gate)
        {
            var (slots, users) = hosts[host];
            if (users > 1)
            {
                hosts[host] = (slots, users - 1);
                return;
            }

            hosts.Remove(host);
            slots.Dispose();
        }
    }
}
