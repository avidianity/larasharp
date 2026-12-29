using Larasharp.Framework.Foundation.Drivers;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Migrations;
using System.Data.Common;

namespace Larasharp.Framework.Database;

/// <summary>Finds the SQL files of a package for the driver of a connection, among everything that is registered as <see cref="PackageSql"/>.</summary>
/// <param name="databases">The databases of the application.</param>
/// <param name="registered">The files of every package and driver. For the same package and driver, the last one counts.</param>
/// <param name="time">The clock for the names of new migrations.</param>
public sealed class PackageSqlFiles(IDatabaseManager databases, IEnumerable<PackageSql> registered, TimeProvider? time = null) : IAsyncDisposable
{
    private readonly PackageSql[] all = [.. registered];
    private readonly Lock sync = new();
    private readonly Dictionary<string, DatabaseConnection> separate = new(StringComparer.Ordinal);
    private bool disposed;

    /// <summary>Gets the reach of the central database.</summary>
    public StoreReach CentralReach => databases.CentralConnection().Driver.ReachOf(databases.CentralOptions);

    /// <summary>Gets a value indicating whether a statement on the central database can block its thread.</summary>
    public bool CentralBlocksThreads => databases.CentralConnection().Driver.BlocksThreads;

    /// <summary>Whether the package provides SQL for the central database, including third-party dialects.</summary>
    public bool SupportsCentral(string package) =>
        all.Any(files => files.Package == package && files.Supports(databases.CentralOptions.Driver));

    /// <summary>
    /// Uses the database of the application, also while a tenant is active, and never a read server. A statement joins the transaction of the
    /// caller on this database.
    /// </summary>
    /// <param name="package">The package whose files run.</param>
    public EmbeddedSql Central(string package) => On(package, DatabaseConnection.ScopeOf(databases.CentralConnection()));

    /// <summary>
    /// Uses the database of the application like <see cref="Central"/>, but each statement has its own connection and never joins a
    /// transaction. What it writes stays when the caller rolls back.
    /// </summary>
    /// <remarks>A database with one writer at a time would wait for the caller itself, so its driver gives a second database for the purpose.</remarks>
    /// <param name="package">The package whose files run.</param>
    /// <param name="purpose">A word for the second database, such as <c>cache</c>.</param>
    public EmbeddedSql Separate(string package, string purpose) => SeparateAccess(package, purpose).Direct;

    /// <summary>Provides non-creating reads for a separate database that initializes on first write.</summary>
    public SeparateSql SeparateAccess(string package, string purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        var connection = databases.CentralConnection();
        var files = Find(package, connection.Driver.Name);
        var options = connection.Driver.OutsideTransactions(databases.CentralOptions, purpose);
        var source = options == databases.CentralOptions ? connection.WriteSource : Open(options, purpose).WriteSource;
        var pooled = files.On(connection.Driver, async (work, cancellationToken) =>
        {
            var opened = await source.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using (opened.ConfigureAwait(false))
                await work(opened, null).ConfigureAwait(false);
        });
        if (source is not IDeferredDatabase storage)
            return new SeparateSql(pooled, pooled, pooled, pooled, null);
        var read = files.On(connection.Driver, async (work, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var opened = storage.OpenExisting(forReading: true);
            await using (opened.ConfigureAwait(false))
                await work(opened, null).ConfigureAwait(false);
        });
        return new SeparateSql(InTurn(source.OpenConnectionAsync), read, pooled, InTurn(_ => ValueTask.FromResult(storage.OpenExisting(forReading: false))), storage);

        EmbeddedSql InTurn(Func<CancellationToken, ValueTask<DbConnection>> open) => new(files, connection.Driver, (work, limit, cancellationToken) =>
            storage.WriteInTurnAsync(open, opened => work(opened, null), limit, cancellationToken));
    }

    /// <summary>Uses the connection that the caller passes, for example the one of a tenant, and joins its transaction.</summary>
    /// <param name="package">The package whose files run.</param>
    /// <param name="connection">The connection. Its driver selects the files.</param>
    public EmbeddedSql On(string package, IDatabaseConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return Find(package, connection.Driver.Name).On(connection);
    }

    /// <summary>
    /// Fails when a package that the application needs has no files for its database, or fewer queries than the same package has for another
    /// driver. It opens no connection.
    /// </summary>
    /// <exception cref="InvalidDataException">The message names the package and what is missing.</exception>
    public void Check()
    {
        var driver = databases.CentralOptions.Driver;
        foreach (var dialects in all.GroupBy(static files => files.Package, StringComparer.Ordinal))
        {
            if (!dialects.Any(static files => files.IsRequired))
                continue;
            CheckDialects(dialects.Key, dialects, driver);
        }
    }

    /// <summary>
    /// Fails when <paramref name="package"/> has no files for the central database driver, or fewer queries than it has for another driver.
    /// It opens no connection.
    /// </summary>
    public void Check(string package)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(package);
        var dialects = all.Where(files => files.Package == package).ToArray();
        if (dialects.Length == 0)
            throw PackageSql.NotRegistered(package);
        CheckDialects(package, dialects, databases.CentralOptions.Driver);
    }

    private void CheckDialects(string package, IEnumerable<PackageSql> dialects, string driver)
    {
        var queries = Find(package, driver).ListQueries().ToHashSet(StringComparer.Ordinal);
        var missing = dialects.SelectMany(static files => files.ListQueries()).Distinct(StringComparer.Ordinal)
            .Where(name => !queries.Contains(name)).Order(StringComparer.Ordinal).ToArray();
        if (missing.Length > 0)
            throw SettingsError.Of(package, $"has incomplete SQL for the database driver '{driver}'. Missing: {string.Join(", ", missing)}.");
    }

    /// <summary>
    /// Writes the migrations for the database of the application that its folders do not have yet. It finds a migration by its name, so a
    /// second call writes nothing.
    /// </summary>
    /// <param name="root">The folder of the application.</param>
    /// <param name="cancellationToken">Stops the wait for another process that publishes.</param>
    /// <param name="packages">The packages whose migrations to write, or none for all packages.</param>
    /// <returns>Every migration of the packages, also those that the application had before.</returns>
    /// <exception cref="InvalidDataException">A package is not registered, or the application needs it and it has no files for its database.</exception>
    public Task<IReadOnlyList<PublishedMigration>> PublishAsync(string root, CancellationToken cancellationToken, params string[] packages)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(packages);
        if (packages.FirstOrDefault(name => !IsRegistered(name)) is { } unknown)
            throw PackageSql.NotRegistered(unknown);
        var chosen = packages.Length == 0 ? all : [.. all.Where(files => packages.Contains(files.Package, StringComparer.Ordinal))];
        return MigrationPublisher.PublishAsync(chosen, databases.CentralOptions.Driver, root, time ?? TimeProvider.System, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        lock (sync)
        {
            if (disposed)
                return ValueTask.CompletedTask;
            disposed = true;
        }

        return DriverLifecycle.DisposeAllAsync([.. separate.Values]);
    }

    private PackageSql Find(string package, string driver)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(package);
        return all.LastOrDefault(files => files.Package == package && files.Supports(driver))
            ?? throw (IsRegistered(package) ? PackageSql.NoFiles(package, driver) : PackageSql.NotRegistered(package));
    }

    private bool IsRegistered(string package) => all.Any(files => files.Package == package);

    /// <summary>All packages with the same purpose share one source, because they share the second database.</summary>
    private DatabaseConnection Open(DatabaseConnectionOptions options, string purpose)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!separate.TryGetValue(purpose, out var connection))
                separate[purpose] = connection = databases.CreateConnection(options);
            return connection;
        }
    }
}
