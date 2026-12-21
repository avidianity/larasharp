using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation;
using System.Collections.Concurrent;

namespace Larasharp.Framework.Database;

/// <summary>Manages named database connections, driver resolution, and query listeners.</summary>
public sealed class DatabaseManager : IDatabaseManager
{
    private readonly IServiceProvider? services;
    private readonly IReadOnlyDictionary<string, IDatabaseDriver>? drivers;
    private readonly string defaultConnection;
    private readonly string? directory;
    private readonly ConcurrentDictionary<string, DatabaseConnectionOptions> configurations = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<DatabaseConnection>> connections = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, Action<QueryExecuted>> listeners = new();
    private int destructiveProhibited;
    private int disposed;

    public DatabaseManager(
        IServiceProvider services,
        DatabaseConnectionOptions defaultOptions,
        string? directory = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(defaultOptions);
        this.services = services;
        defaultConnection = defaultOptions.Name;
        this.directory = directory;
        configurations[defaultOptions.Name] = defaultOptions;
    }

    public DatabaseManager(
        IReadOnlyDictionary<string, IDatabaseDriver> drivers,
        DatabaseConnectionOptions defaultOptions,
        string? directory = null)
    {
        ArgumentNullException.ThrowIfNull(drivers);
        ArgumentNullException.ThrowIfNull(defaultOptions);
        this.drivers = drivers;
        defaultConnection = defaultOptions.Name;
        this.directory = directory;
        configurations[defaultOptions.Name] = defaultOptions;
    }

    public bool DestructiveCommandsProhibited => Volatile.Read(ref destructiveProhibited) != 0;

    public void ProhibitDestructiveCommands(bool prohibit = true) =>
        Volatile.Write(ref destructiveProhibited, prohibit ? 1 : 0);

    public void AddConnection(DatabaseConnectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        if (!configurations.TryAdd(options.Name, options))
            throw new InvalidOperationException($"Database connection '{options.Name}' is already registered.");
    }

    public IDatabaseConnection Connection(string? name = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        var key = string.IsNullOrWhiteSpace(name) ? defaultConnection : name;
        if (!configurations.TryGetValue(key, out var options))
            throw new KeyNotFoundException($"Database connection '{key}' is not configured.");
        var lazy = connections.GetOrAdd(key, _ => new Lazy<DatabaseConnection>(() => BuildConnection(options)));
        try
        {
            return lazy.Value;
        }
        catch
        {
            connections.TryRemove(new KeyValuePair<string, Lazy<DatabaseConnection>>(key, lazy));
            throw;
        }
    }

    public IDisposable Listen(Action<QueryExecuted> listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        var id = Guid.NewGuid();
        listeners[id] = listener;
        return new Subscription(listeners, id);
    }

    public IDisposable WhenQueryingForLongerThan(TimeSpan threshold, Action<QueryExecuted> listener)
    {
        if (threshold < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(threshold), "Threshold cannot be negative.");
        ArgumentNullException.ThrowIfNull(listener);
        return Listen(executed =>
        {
            if (executed.Duration >= threshold)
                listener(executed);
        });
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return ValueTask.CompletedTask;
        var created = connections.Values.Where(lazy => lazy.IsValueCreated).Select(lazy => lazy.Value).ToArray();
        connections.Clear();
        return DriverLifecycle.DisposeAllAsync(created);
    }

    private DatabaseConnection BuildConnection(DatabaseConnectionOptions options)
    {
        var driver = ResolveDriver(options.Driver);
        var writeSource = driver.CreateDataSource(options, useReadReplica: false);
        try
        {
            var readSource = options.HasReadReplica
                ? driver.CreateDataSource(options, useReadReplica: true)
                : writeSource;
            return new DatabaseConnection(options.Name, driver, writeSource, readSource, options.Sticky, directory, Emit);
        }
        catch
        {
            writeSource.Dispose();
            throw;
        }
    }

    private IDatabaseDriver ResolveDriver(string driverName)
    {
        if (drivers is not null)
        {
            return drivers.TryGetValue(driverName, out var driver)
                ? driver
                : throw new InvalidOperationException($"Database driver '{driverName}' is not registered.");
        }
        return services!.GetKeyedService<IDatabaseDriver>(driverName)
            ?? throw new InvalidOperationException($"Database driver '{driverName}' is not registered.");
    }

    private void Emit(QueryExecuted executed)
    {
        foreach (var listener in listeners.Values)
            listener(executed);
    }

    private sealed class Subscription(ConcurrentDictionary<Guid, Action<QueryExecuted>> listeners, Guid id) : IDisposable
    {
        public void Dispose() => listeners.TryRemove(id, out _);
    }
}
