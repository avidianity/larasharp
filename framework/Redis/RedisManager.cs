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
    private bool disposed;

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
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!entries.TryAdd(options.Name, new Entry(options)))
                throw new InvalidOperationException($"Redis connection '{options.Name}' is already registered.");
        }
    }

    public IRedisConnection Connection(string? name = null)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var target = string.IsNullOrWhiteSpace(name) ? defaultName : name;
            if (!entries.TryGetValue(target, out var entry))
                throw new KeyNotFoundException($"Redis connection '{target}' is not configured.");
            if (entry.Connection is null)
            {
                var multiplexer = openMultiplexer(entry.Options.ConnectionString);
                entry.Multiplexer = multiplexer;
                entry.Connection = new RedisConnection(entry.Options.Name, multiplexer, entry.Options.Database, entry.Options.KeyPrefix ?? "");
                entry.Owned = true;
            }
            return entry.Connection;
        }
    }

    public async ValueTask DisposeAsync()
    {
        IConnectionMultiplexer[] owned;
        lock (sync)
        {
            if (disposed)
                return;
            disposed = true;
            owned = entries.Values.Where(entry => entry.Owned && entry.Multiplexer is not null)
                .Select(entry => entry.Multiplexer!).ToArray();
            entries.Clear();
        }
        foreach (var multiplexer in owned)
            await multiplexer.DisposeAsync().ConfigureAwait(false);
    }

    private sealed class Entry(RedisConnectionOptions options)
    {
        public RedisConnectionOptions Options { get; } = options;
        public IConnectionMultiplexer? Multiplexer { get; set; }
        public RedisConnection? Connection { get; set; }
        public bool Owned { get; set; }
    }
}
