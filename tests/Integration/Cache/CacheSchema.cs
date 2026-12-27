using Larasharp.Tests.Support.Database;

namespace Larasharp.Tests.Integration.Cache;

internal static class CacheSchema
{
    private static readonly Lazy<Task> Migration = new(ApplyAsync);

    internal static Task EnsureAsync() => Migration.Value;

    internal static async Task<CentralPostgres> OpenAsync()
    {
        await EnsureAsync().ConfigureAwait(false);
        return new CentralPostgres(Environment.GetEnvironmentVariable("DRIVER_POSTGRES")!);
    }

    private static async Task ApplyAsync()
    {
        var connection = Environment.GetEnvironmentVariable("DRIVER_POSTGRES")!;
        var path = Path.Combine(AppContext.BaseDirectory, "database", "migrations", "pgsql", "20261227000000_cache.sql");
        var migration = await File.ReadAllTextAsync(path, CancellationToken.None).ConfigureAwait(false);
        await TemplateDatabase.ExecuteAsync(connection, migration.Split("-- +migrate Down", StringSplitOptions.None)[0]).ConfigureAwait(false);
    }
}
