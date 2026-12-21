using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Npgsql;
using System.Collections.Concurrent;

namespace Larasharp.Framework.Bootstrap.Http;

internal sealed class HttpPostgres(NpgsqlDataSource dataSource, string prefix) : IInitializable
{
    private static readonly ConcurrentDictionary<string, string> Statements = new(StringComparer.Ordinal);

    public NpgsqlDataSource DataSource => dataSource;
    public string LimitScope { get; } = prefix + "limit";
    public string ClaimScope { get; } = prefix + "claim";

    public static HttpPostgres Create(ApplicationOptions config, NpgsqlDataSource dataSource) =>
        new(dataSource, $"http:{config.App.Environment}:{HttpRedis.Hash(config.App.Name)}:");

    public Task EnsureSchemaAsync(CancellationToken cancellationToken) =>
        DriverLifecycle.InitializeAsync(this, cancellationToken);

    public NpgsqlCommand CreateCommand(string query, params object[] values)
    {
        var command = dataSource.CreateCommand(Sql(query));
        foreach (var value in values)
            command.Parameters.AddWithValue(value);
        return command;
    }

    async Task IInitializable.InitializeAsync(CancellationToken cancellationToken)
    {
        using var command = dataSource.CreateCommand(Sql("http_schema"));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static string Sql(string name) => Statements.GetOrAdd(name, static resource =>
    {
        var full = $"Larasharp.Framework.Bootstrap.{resource}.sql";
        using var stream = typeof(HttpPostgres).Assembly.GetManifestResourceStream(full)
            ?? throw new InvalidOperationException($"Missing embedded resource {full}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });
}
