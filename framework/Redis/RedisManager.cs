using Larasharp.Framework.Foundation;
using Larasharp.Framework.Redis.Contracts;
using StackExchange.Redis;

namespace Larasharp.Framework.Redis;

/// <summary>Manages named Redis connections and underlying multiplexers.</summary>
public sealed class RedisManager : IRedisManager
{
    private readonly Lock sync = new();
    private readonly string defaultName;
    private readonly Func<string, IConnectionMultiplexer> openMultiplexer;
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private int disposed;

    public RedisManager(
        RedisConnectionOptions defaultOptions,
        IConnectionMultiplexer? sharedDefaultMultiplexer = null,
        Func<string, IConnectionMultiplexer>? connector = null)
    {
        ArgumentNullException.ThrowIfNull(defaultOptions);
        defaultOptions.Validate();
        defaultName = defaultOptions.Name;
        openMultiplexer = connector ?? (cs => ConnectionMultiplexer.Connect(cs));
        var initial = sharedDefaultMultiplexer is null
            ? new Entry(defaultOptions)
            : new Entry(defaultOptions)
            {
                Multiplexer = sharedDefaultMultiplexer,
                Connection = new RedisConnection(defaultOptions.Name, sharedDefaultMultiplexer, defaultOptions.Database, defaultOptions.KeyPrefix ?? ""),
                Owned = false,
            };
        entries[defaultOptions.Name] = initial;
    }

    public void AddConnection(RedisConnectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
            if (!entries.TryAdd(options.Name, new Entry(options)))
                throw new InvalidOperationException($"Redis connection '{options.Name}' is already registered.");
        }
    }

    public IRedisConnection Connection(string? name = null)
    {
        var entry = ResolveEntry(name);
        if (Volatile.Read(ref entry.Connection) is { } existing)
            return existing;

        lock (entry.Sync)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
            if (entry.Connection is { } cached)
                return cached;
            var multiplexer = openMultiplexer(entry.Options.ConnectionString);
            if (Volatile.Read(ref disposed) != 0)
            {
                multiplexer.Dispose();
                throw new ObjectDisposedException(nameof(RedisManager));
            }
            entry.Multiplexer = multiplexer;
            entry.Owned = true;
            var created = new RedisConnection(entry.Options.Name, multiplexer, entry.Options.Database, entry.Options.KeyPrefix ?? "");
            Volatile.Write(ref entry.Connection, created);
            return created;
        }
    }

    public IReadOnlyDictionary<string, IRedisConnection> Connections()
    {
        Entry[] snapshot;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
            snapshot = [.. entries.Values];
        }

        var active = new Dictionary<string, IRedisConnection>(StringComparer.Ordinal);
        foreach (var entry in snapshot)
        {
            if (Volatile.Read(ref entry.Connection) is { } connection)
                active[entry.Options.Name] = connection;
        }

        return active;
    }

    public ValueTask PurgeAsync(string? name = null)
    {
        var entry = ResolveEntry(name);
        IConnectionMultiplexer? toDispose;
        lock (entry.Sync)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
            toDispose = entry.Owned ? entry.Multiplexer : null;
            entry.Multiplexer = null;
            entry.Owned = false;
            Volatile.Write(ref entry.Connection, null);
        }

        return toDispose is null ? ValueTask.CompletedTask : toDispose.DisposeAsync();
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return ValueTask.CompletedTask;
        Entry[] snapshot;
        lock (sync)
        {
            snapshot = [.. entries.Values];
            entries.Clear();
        }

        List<IAsyncDisposable> owned = [];
        foreach (var entry in snapshot)
        {
            lock (entry.Sync)
            {
                if (entry.Owned && entry.Multiplexer is not null)
                    owned.Add(entry.Multiplexer);
                entry.Multiplexer = null;
                entry.Owned = false;
                Volatile.Write(ref entry.Connection, null);
            }
        }
        return DriverLifecycle.DisposeAllAsync(owned);
    }

    private Entry ResolveEntry(string? name)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
            var target = string.IsNullOrWhiteSpace(name) ? defaultName : name;
            if (!entries.TryGetValue(target, out var entry))
                throw new KeyNotFoundException($"Redis connection '{target}' is not configured.");
            return entry;
        }
    }

    private sealed class Entry(RedisConnectionOptions options)
    {
        public Lock Sync { get; } = new();
        public RedisConnectionOptions Options { get; } = options;
        public IConnectionMultiplexer? Multiplexer { get; set; }
        public RedisConnection? Connection;
        public bool Owned { get; set; }
    }
}
