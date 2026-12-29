using Larasharp.Framework.Configuration;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using System.Data.Common;

namespace Larasharp.Framework.Cache.Drivers;

public sealed class DatabaseCache(PackageSqlFiles files) : ICacheDriver, IHealthCheck, ISingleServerOnly
{
    private readonly SeparateSql database = files.SeparateAccess(DatabaseCacheServiceProvider.Package, "cache");
    private volatile bool ready;

    public bool IsUnavailable(Exception exception) => exception is TimeoutException or IOException or UnauthorizedAccessException || database.Write.IsUnavailable(exception);

    public StoreReach Reach => files.CentralReach;
    public bool BlocksThreads => files.CentralBlocksThreads;
    public bool IsSingleServerOnly => Reach != StoreReach.Everywhere;
    public string SingleServerReason => Reach == StoreReach.Process
        ? "DatabaseCache stores cache entries and locks in a database in process memory."
        : "DatabaseCache stores cache entries and locks in a database that other servers cannot reach.";
    public string SingleServerFix => "Set DB_CONNECTION to a database that all servers share, set CACHE_STORE to a shared cache, or register a shared ICacheDriver.";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (database.Storage is { } storage)
        {
            if (storage.WriteProblem is { } reason)
                return HealthCheckResult.Unhealthy(reason);
            await ExecuteAsync(new CacheOperation("data:health", "probe", CacheVerb.Get), cancellationToken).ConfigureAwait(false);
            return HealthCheckResult.Healthy();
        }
        var problem = await CheckSchemaAsync(cancellationToken).ConfigureAwait(false);
        return problem is null ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy(SchemaError(problem).Message);
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (await ProblemAsync(cancellationToken).ConfigureAwait(false) is { } problem)
            throw SchemaError(problem);
    }

    private static InvalidDataException SchemaError(string problem) =>
        SettingsError.Of("The table", problem);

    private bool StorageExists()
    {
        if (database.Storage?.Exists != false)
            return true;
        ready = false;
        return false;
    }

    private Task<string?> ProblemAsync(CancellationToken token) =>
        StorageExists() && ready ? Task.FromResult<string?>(null) : CheckSchemaAsync(token);

    private async Task<string?> CheckSchemaAsync(CancellationToken token)
    {
        var rows = await database.Write.ListAsync("schema", static row => row.IsDBNull(0) ? null : row.GetString(0), token).ConfigureAwait(false);
        var problem = rows.FirstOrDefault(static value => value is not null);
        ready = problem is null;
        return problem;
    }

    public async Task<int> PruneAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (database.Storage is null)
            await InitializeAsync(cancellationToken).ConfigureAwait(false);
        else if (!StorageExists())
            return 0;
        return await PruneTableAsync("prune", cancellationToken).ConfigureAwait(false)
            + await PruneTableAsync("lock_prune", cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> PruneTableAsync(string query, CancellationToken token)
    {
        try
        {
            return await database.UpdateExisting.ExecuteAsync(query, token).ConfigureAwait(false);
        }
        catch (DbException error) when (database.Storage?.IsMissingTable(error) == true)
        {
            return 0;
        }
    }

    private static bool CanInsert(CacheOperation operation) =>
        operation is { Verb: CacheVerb.Put or CacheVerb.Add or CacheVerb.Increment, Lifetime: not null };

    public async Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        operation.Validate();
        cancellationToken.ThrowIfCancellationRequested();
        if (database.Storage is not null && !CanInsert(operation))
        {
            if (!StorageExists())
                return null;
        }
        else if (await ProblemAsync(cancellationToken).ConfigureAwait(false) is { } problem)
        {
            if (operation.Verb == CacheVerb.Get)
                return null;
            throw SchemaError(problem);
        }
        return await RunAsync(operation, cancellationToken).ConfigureAwait(false);
    }

    private static string Query(CacheOperation operation)
    {
        var prefix = operation.IsLock ? "lock_" : "";
        var query = operation.Verb switch
        {
            CacheVerb.Increment when operation.Lifetime is null => "adjust",
            CacheVerb.Put or CacheVerb.Add or CacheVerb.Increment => "write",
            _ => operation.Verb.Label(),
        };
        return prefix + query;
    }

    private async Task<CacheEntry?> RunAsync(CacheOperation operation, CancellationToken cancellationToken)
    {
        try
        {
            if (operation.Verb == CacheVerb.Clear)
            {
                await database.UpdateExisting.ExecuteAsync("clear", cancellationToken, ("scope", operation.Scope)).ConfigureAwait(false);
                return null;
            }
            return await WriteOrReadAsync(operation, cancellationToken).ConfigureAwait(false);
        }
        catch (DbException error) when (!CanInsert(operation) && database.Storage?.IsMissingTable(error) == true)
        {
            return null;
        }
        catch (DbException error) when (operation.Verb == CacheVerb.Increment &&
            (error.SqlState is "22P02" or "23502" || error.Message.Contains("NOT NULL constraint failed", StringComparison.OrdinalIgnoreCase)))
        {
            throw new FormatException(CacheOperation.InvalidCounter, error);
        }
        catch (DbException error) when (error.SqlState == "22003" || error.Message.Contains("integer overflow", StringComparison.OrdinalIgnoreCase))
        {
            throw new OverflowException("Cache counter overflow.", error);
        }
    }

    private async Task<CacheEntry?> WriteOrReadAsync(CacheOperation operation, CancellationToken cancellationToken)
    {
        var query = Query(operation);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Adjust only live counters. If another writer opens the window first, count against its window.
            if (operation is { Verb: CacheVerb.Increment, Lifetime: not null })
            {
                var adjust = Query(operation with { Lifetime = null });
                if (await ExecuteQueryAsync(adjust, operation, cancellationToken).ConfigureAwait(false) is { } count)
                    return count;
            }
            var entry = await ExecuteQueryAsync(query, operation, cancellationToken).ConfigureAwait(false);
            if (!RetryWrite(operation, entry))
                return operation.Verb == CacheVerb.Forget && entry?.Remaining <= TimeSpan.Zero ? null : entry;
        }
    }

    // A concurrent insert of a missing key can roll back after the proposed window has expired.
    private static bool RetryWrite(CacheOperation operation, CacheEntry? entry) =>
        operation.Lifetime is not null && operation.Verb switch
        {
            CacheVerb.Add => entry?.Remaining <= TimeSpan.Zero,
            CacheVerb.Put or CacheVerb.Increment => entry is null || entry.Remaining <= TimeSpan.Zero,
            _ => false,
        };

    // Only the connections of a known store are pooled. The others open the file each time so that a look never creates it.
    private EmbeddedSql SqlFor(CacheOperation operation) => operation.Verb == CacheVerb.Get
        ? ready ? database.Direct : database.Read
        : ready || CanInsert(operation) ? database.Write : database.UpdateExisting;

    private Task<CacheEntry?> ExecuteQueryAsync(string query, CacheOperation operation, CancellationToken cancellationToken) =>
        SqlFor(operation).FirstAsync(query,
            static row => new CacheEntry(row.GetString(0), TimeSpan.FromMilliseconds(row.GetInt64(1))),
            cancellationToken, ("scope", operation.Scope), ("key", operation.Key), ("value", operation.Value),
            ("ttl", (long)operation.Lifetime.GetValueOrDefault().TotalMilliseconds),
            ("expected", operation.Expected ?? ""), ("verb", operation.Verb.ToString()));
}
