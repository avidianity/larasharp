using System.Collections.Concurrent;
using Npgsql;

namespace Larasharp.Platform.Drivers;

public sealed class PostgresCache(NpgsqlDataSource source) : CacheBackend
{
    private static readonly ConcurrentDictionary<string, string> Statements = new(StringComparer.Ordinal);

    public async Task<int> PruneAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        using var command = source.CreateCommand(Sql("prune"));
        command.Parameters.AddWithValue(now.ToUnixTimeMilliseconds());
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task InitializeAsync()
    {
        using var command = source.CreateCommand(Sql("schema"));
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    internal override async Task<string?> ExecuteAsync(Operation operation)
    {
        var query = operation.Verb switch
        {
            "put" or "add" or "increment" => "write",
            _ => operation.Verb,
        };
        using var command = source.CreateCommand(Sql(query));
        var parameters = command.Parameters;
        parameters.AddWithValue(operation.Scope);
        if (query != "clear")
        {
            parameters.AddWithValue(operation.Key);
            parameters.AddWithValue(operation.Now);
        }

        if (query is "write" or "release")
        {
            parameters.AddWithValue(operation.Value);
        }

        if (query == "write")
        {
            parameters.AddWithValue(operation.Until);
            parameters.AddWithValue(operation.Verb);
        }

        return (string?)await command.ExecuteScalarAsync().ConfigureAwait(false);
    }

    private static string Sql(string name) => Statements.GetOrAdd(name, static resource =>
    {
        var type = typeof(PostgresCache);
        using var stream = type.Assembly.GetManifestResourceStream(type, resource + ".sql");
        using var reader = new StreamReader(stream!);
        return reader.ReadToEnd();
    });
}
