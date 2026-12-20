using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using System.Collections.Concurrent;
using Npgsql;

namespace Larasharp.Framework.Cache.Drivers;

public sealed class PostgresCache(NpgsqlDataSource source) : ICacheDriver, IInitializable
{
    private static readonly ConcurrentDictionary<string, string> Statements = new(StringComparer.Ordinal);

    public async Task<int> PruneAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await DriverLifecycle.InitializeAsync(this, cancellationToken).ConfigureAwait(false);
        using var command = source.CreateCommand(Sql("prune"));
        command.Parameters.AddWithValue(now.ToUnixTimeMilliseconds());
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task InitializeAsync() => DriverLifecycle.InitializeAsync(this, CancellationToken.None);

    Task IInitializable.InitializeAsync(CancellationToken cancellationToken) => InitializeAsync(cancellationToken);

    private async Task InitializeAsync(CancellationToken cancellationToken)
    {
        using var command = source.CreateCommand(Sql("schema"));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<string?> ExecuteAsync(CacheOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var query = Query(operation);
        using var command = CreateCommand(query, operation);
        var parameters = command.Parameters;
        if (query is "write" or "release")
        {
            parameters.AddWithValue(operation.Value);
        }

        if (query == "write")
        {
            parameters.AddWithValue(operation.Until);
            parameters.AddWithValue(operation.Verb);
        }

        var result = await command.ExecuteScalarAsync().ConfigureAwait(false);
        if (query == "get" && result is DBNull)
        {
            using var cleanup = CreateCommand("expire", operation);
            await cleanup.ExecuteNonQueryAsync().ConfigureAwait(false);
            return null;
        }
        return (string?)result;
    }

    private NpgsqlCommand CreateCommand(string query, CacheOperation operation)
    {
        var command = source.CreateCommand(Sql(query));
        var parameters = command.Parameters;
        parameters.AddWithValue(operation.Scope);
        if (query != "clear")
        {
            parameters.AddWithValue(operation.Key);
            parameters.AddWithValue(operation.Now);
        }

        return command;
    }

    private static string Query(CacheOperation operation) => operation.Verb switch
    {
        "put" or "add" or "increment" => "write",
        "get" or "forget" or "release" or "clear" => operation.Verb,
        _ => throw new ArgumentException("Unknown cache operation.", nameof(operation)),
    };

    private static string Sql(string name) => Statements.GetOrAdd(name, static resource =>
    {
        var type = typeof(CacheStore);
        using var stream = type.Assembly.GetManifestResourceStream(type, resource + ".sql");
        using var reader = new StreamReader(stream!);
        return reader.ReadToEnd();
    });
}
