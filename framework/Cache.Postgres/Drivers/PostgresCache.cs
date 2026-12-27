using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Cache.Drivers;

/// <summary>Keeps the cache in the database of the application. An entry stays when the caller rolls back its transaction.</summary>
/// <param name="files">The SQL files of the installed packages.</param>
public sealed class PostgresCache(PackageSqlFiles files) : ICacheDriver, IInitializable
{
    private readonly EmbeddedSql sql = files.Separate(PostgresCacheServiceProvider.Package, "cache");

    public async Task<int> PruneAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await DriverLifecycle.InitializeAsync(this, cancellationToken).ConfigureAwait(false);
        return await sql.ExecuteAsync("prune", cancellationToken, ("now", now.ToUnixTimeMilliseconds())).ConfigureAwait(false);
    }

    public Task InitializeAsync() => DriverLifecycle.InitializeAsync(this, CancellationToken.None);

    /// <remarks>PostgreSQL runs all statements of one file in one transaction, which holds the lock of the file until the table exists.</remarks>
    Task IInitializable.InitializeAsync(CancellationToken cancellationToken) => sql.ExecuteAsync("schema", cancellationToken);

    public async Task<string?> ExecuteAsync(CacheOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var query = Query(operation);
        var values = await RunAsync(query, operation).ConfigureAwait(false);
        if (values.Count == 0)
            return null;
        if (query == "get" && values[0] is null)
            await RunAsync("expire", operation).ConfigureAwait(false);
        return values[0];
    }

    private Task<List<string?>> RunAsync(string query, CacheOperation operation) =>
        sql.ListAsync(query, static reader => reader.IsDBNull(0) ? null : reader.GetString(0), CancellationToken.None,
            ("scope", operation.Scope), ("key", operation.Key), ("now", operation.Now),
            ("value", operation.Value), ("until", operation.Until), ("verb", operation.Verb));

    private static string Query(CacheOperation operation) => operation.Verb switch
    {
        "put" or "add" or "increment" => "write",
        "get" or "forget" or "release" or "clear" => operation.Verb,
        _ => throw new ArgumentException("Unknown cache operation.", nameof(operation)),
    };
}
