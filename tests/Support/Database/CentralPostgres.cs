using Larasharp.Framework.Bootstrap.Http;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Queue;
using Npgsql;

namespace Larasharp.Tests.Support.Database;

/// <summary>
/// The central PostgreSQL database of an application with the SQL files of the framework, for tests that create a store by hand. Without a
/// connection string it opens no connection, because nothing listens on its address.
/// </summary>
internal sealed class CentralPostgres : IAsyncDisposable
{
    public CentralPostgres(string connection = "Host=127.0.0.1;Port=1;Database=test;Username=test")
    {
        Databases = new DatabaseManager(
            new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["pgsql"] = new PostgresDatabaseDriver() },
            PostgresConnectionOptions.FromConnectionString("default", connection));
        Source = (NpgsqlDataSource)Databases.CentralConnection().WriteSource;
        Files = CreateFiles(Databases);
    }

    public DatabaseManager Databases { get; }

    public PackageSqlFiles Files { get; }

    /// <summary>Gets the source of the central connection, so a transaction on it is one that the stores join.</summary>
    public NpgsqlDataSource Source { get; }

    /// <summary>Gives the files that the packages register themselves.</summary>
    public static PackageSqlFiles CreateFiles(IDatabaseManager databases)
    {
        var services = new ServiceCollection();
        new DatabaseQueueServiceProvider().Register(services);
        new DatabaseCacheServiceProvider().Register(services);
        using var provider = services.BuildServiceProvider();
        return new PackageSqlFiles(databases, [.. provider.GetServices<PackageSql>(), .. HttpPostgres.Files]);
    }

    /// <summary>Registers what the database packages register for an application.</summary>
    public IServiceCollection AddTo(IServiceCollection services) =>
        services.AddSingleton<IDatabaseManager>(Databases).AddSingleton(Files).AddSingleton(Source);

    public async ValueTask DisposeAsync()
    {
        await Files.DisposeAsync().ConfigureAwait(false);
        await Databases.DisposeAsync().ConfigureAwait(false);
    }
}
