using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using System.Data.Common;

namespace Larasharp.Framework.Cache.Drivers;

public sealed class DatabaseCache(PackageSqlFiles files) : ICacheDriver, IHealthCheck, ISingleServerOnly
{
    private readonly EmbeddedSql sql = files.Separate(DatabaseCacheServiceProvider.Package, "cache");
    private volatile bool ready;

    public StoreReach Reach => files.CentralReach;
    public bool IsSingleServerOnly => Reach != StoreReach.Everywhere;
    public string SingleServerReason => "The selected database cannot share cache entries across servers.";
    public string SingleServerFix => "Select a shared database or another shared cache store.";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var missing = await InspectAsync(cancellationToken).ConfigureAwait(false);
        return missing is null ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy(Message(missing));
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (await MissingAsync(cancellationToken).ConfigureAwait(false) is { } missing)
            throw new InvalidOperationException(Message(missing));
    }

    private static string Message(string missing) =>
        $"The table {missing} is missing. Run 'larasharp migrations:publish' and 'larasharp migrate'.";

    private Task<string?> MissingAsync(CancellationToken token) =>
        ready ? Task.FromResult<string?>(null) : InspectAsync(token);

    private async Task<string?> InspectAsync(CancellationToken token)
    {
        var rows = await sql.ListAsync("schema", static row => row.IsDBNull(0) ? null : row.GetString(0), token).ConfigureAwait(false);
        var missing = rows.FirstOrDefault();
        ready = missing is null;
        return missing;
    }

    public async Task<int> PruneAsync(CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        var data = await sql.ExecuteAsync("prune", cancellationToken).ConfigureAwait(false);
        return data + await sql.ExecuteAsync("lock_prune", cancellationToken).ConfigureAwait(false);
    }

    public async Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        operation.Validate();
        if (await MissingAsync(cancellationToken).ConfigureAwait(false) is { } missing)
        {
            if (operation.Verb == CacheVerb.Get)
                return null;
            throw new InvalidOperationException(Message(missing));
        }
        if (operation.Verb == CacheVerb.Clear)
        {
            await sql.ExecuteAsync("clear", cancellationToken, ("scope", operation.Scope)).ConfigureAwait(false);
            return null;
        }
        return await RunAsync(operation, cancellationToken).ConfigureAwait(false);
    }

    private static string Query(CacheOperation operation)
    {
        var prefix = operation.Scope.StartsWith("locks:", StringComparison.Ordinal) ? "lock_" : "";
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
            var entry = await sql.FirstAsync(Query(operation),
                static row => new CacheEntry(row.GetString(0), TimeSpan.FromMilliseconds(row.GetInt64(1))),
                cancellationToken, ("scope", operation.Scope), ("key", operation.Key), ("value", operation.Value),
                ("ttl", (long)operation.Lifetime.GetValueOrDefault().TotalMilliseconds),
                ("expected", operation.Expected ?? ""), ("verb", operation.Verb.ToString())).ConfigureAwait(false);
            return entry?.Remaining <= TimeSpan.Zero ? null : entry;
        }
        catch (DbException error) when (operation.Verb == CacheVerb.Increment &&
            (error.SqlState == "22P02" || error.Message.Contains("NOT NULL constraint failed", StringComparison.OrdinalIgnoreCase)))
        {
            throw new FormatException(CacheOperation.InvalidCounter, error);
        }
        catch (DbException error) when (error.SqlState == "22003" || error.Message.Contains("integer overflow", StringComparison.OrdinalIgnoreCase))
        {
            throw new OverflowException("Cache counter overflow.", error);
        }
    }
}
