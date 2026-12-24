using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Npgsql;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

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

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "SQL text is loaded from an embedded manifest resource.")]
    async Task IInitializable.InitializeAsync(CancellationToken cancellationToken)
    {
        var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = Sql("http_schema");
                await using (command.ConfigureAwait(false))
                    await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    internal static string Sql(string name) => Statements.GetOrAdd(name, static resource =>
    {
        var full = $"Larasharp.Framework.Bootstrap.pgsql.{resource}.sql";
        using var stream = typeof(HttpPostgres).Assembly.GetManifestResourceStream(full)
            ?? throw new InvalidOperationException($"Missing embedded resource {full}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });
}
