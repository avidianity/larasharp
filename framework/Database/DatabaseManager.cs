using Larasharp.Framework.Foundation.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database.Contracts;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Database;

/// <summary>Manages named database connections, driver resolution, and query listeners.</summary>
public sealed class DatabaseManager : IDatabaseManager
{
    private readonly IServiceProvider? services;
    private readonly Dictionary<string, IDatabaseDriver>? drivers;
    private readonly string? directory;
    private readonly ConcurrentDictionary<string, Entry> entries = new(StringComparer.Ordinal);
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
        CentralOptions = defaultOptions;
        this.directory = directory;
        entries[defaultOptions.Name] = new Entry(defaultOptions);
    }

    public DatabaseManager(
        IReadOnlyDictionary<string, IDatabaseDriver> drivers,
        DatabaseConnectionOptions defaultOptions,
        string? directory = null)
    {
        ArgumentNullException.ThrowIfNull(drivers);
        ArgumentNullException.ThrowIfNull(defaultOptions);
        this.drivers = drivers.ToDictionary(
            pair => DatabaseOptions.NormalizeDriverName(pair.Key),
            pair => pair.Value,
            StringComparer.Ordinal);
        CentralOptions = defaultOptions;
        this.directory = directory;
        entries[defaultOptions.Name] = new Entry(defaultOptions);
    }

    /// <inheritdoc />
    public DatabaseConnectionOptions CentralOptions { get; }

    public bool DestructiveCommandsProhibited => Volatile.Read(ref destructiveProhibited) != 0;

    public void ProhibitDestructiveCommands(bool prohibit = true) =>
        Volatile.Write(ref destructiveProhibited, prohibit ? 1 : 0);

    public void AddConnection(DatabaseConnectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        if (!entries.TryAdd(options.Name, new Entry(options)))
            throw new InvalidOperationException($"Database connection '{options.Name}' is already registered.");
    }

    public IDatabaseConnection Connection(string? name = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        return string.IsNullOrWhiteSpace(name)
            ? services?.GetService<ICurrentConnection>()?.Find() ?? CentralConnection()
            : Named(name);
    }

    public IDatabaseConnection CentralConnection() => Named(CentralOptions.Name);

    public DatabaseConnection CreateConnection(DatabaseConnectionOptions options, string? directory = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        return BuildConnection(options, directory ?? this.directory);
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
        var snapshot = entries.Values.ToArray();
        entries.Clear();
        List<IAsyncDisposable> created = [];
        foreach (var entry in snapshot)
        {
            lock (entry.Sync)
            {
                if (entry.Connection is { } connection)
                    created.Add(connection);
                Volatile.Write(ref entry.Connection, null);
            }
        }
        return DriverLifecycle.DisposeAllAsync(created);
    }

    private DatabaseConnection Named(string key)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        if (!entries.TryGetValue(key, out var entry))
            throw new KeyNotFoundException($"Database connection is not configured. Registered: {string.Join(", ", entries.Keys.Where(DriverName.IsValid).Order(StringComparer.Ordinal))}.");
        if (Volatile.Read(ref entry.Connection) is { } existing)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
            return existing;
        }
        lock (entry.Sync)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
            if (entry.Connection is { } cached)
                return cached;
            var created = BuildConnection(entry.Options, directory);
            if (Volatile.Read(ref disposed) != 0)
            {
                created.Dispose();
                throw new ObjectDisposedException(nameof(DatabaseManager));
            }
            Volatile.Write(ref entry.Connection, created);
            return created;
        }
    }

    private DatabaseConnection BuildConnection(DatabaseConnectionOptions options, string? queryDirectory)
    {
        var driver = ResolveDriver(options.Driver);
        var writeSource = driver.CreateDataSource(options, useReadReplica: false);
        try
        {
            var readSource = options.HasReadReplica
                ? driver.CreateDataSource(options, useReadReplica: true)
                : writeSource;
            return new DatabaseConnection(options.Name, driver, writeSource, readSource, options.Sticky, queryDirectory, Emit)
                .WithDestructiveGuard(() => DestructiveCommandsProhibited);
        }
        catch
        {
            writeSource.Dispose();
            throw;
        }
    }

    private IDatabaseDriver ResolveDriver(string driverName)
    {
        var normalized = DatabaseOptions.NormalizeDriverName(driverName);
        if (drivers is not null)
        {
            return drivers.TryGetValue(normalized, out var driver)
                ? driver
                : throw UnregisteredDriver(normalized);
        }
        return services!.GetKeyedService<IDatabaseDriver>(normalized)
            ?? throw UnregisteredDriver(normalized);
    }

    private InvalidOperationException UnregisteredDriver(string normalized)
    {
        IEnumerable<string> names = drivers is null
            ? services!.DriverNames<IDatabaseDriver>()
            : drivers.Keys;
        return new InvalidOperationException(SettingsError.UnregisteredDriver("DB_CONNECTION", normalized,
            registered: [.. names.Where(DriverName.IsValid).Order(StringComparer.Ordinal)]).Message);
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Query listeners are isolated so one faulty listener cannot abort remaining listeners or mask database exceptions.")]
    private void Emit(QueryExecuted executed)
    {
        foreach (var listener in listeners.Values)
        {
            try
            {
                listener(executed);
            }
            catch (Exception)
            {
                // Listener failures must not break query execution or skip remaining listeners.
            }
        }
    }

    private sealed class Entry(DatabaseConnectionOptions options)
    {
        public Lock Sync { get; } = new();
        public DatabaseConnectionOptions Options { get; } = options;
        public DatabaseConnection? Connection;
    }

    private sealed class Subscription(ConcurrentDictionary<Guid, Action<QueryExecuted>> listeners, Guid id) : IDisposable
    {
        public void Dispose() => listeners.TryRemove(id, out _);
    }
}
