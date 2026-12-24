using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.OAuth;

/// <summary>Runs the SQL files embedded for the active database driver on the write connection.</summary>
internal sealed class OAuthSql(IDatabaseConnection connection)
{
    internal IDatabaseConnection Connection => connection;

    internal static string Text(string driver, string name)
    {
        var normalized = SqlFileCatalog.NormalizeDriver(driver, nameof(driver));
        SqlFileCatalog.ValidateSegment(name, "Expected a query name.", nameof(name));
        return SqlFileCatalog.ReadEmbedded(typeof(OAuthSql).Assembly, $"Larasharp.Framework.OAuth.Sql.{normalized}.{name}.sql", name);
    }

    internal Task<int> ExecuteAsync(string name, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters) =>
        RunAsync(name, parameters, command => command.ExecuteNonQueryAsync(cancellationToken), cancellationToken);

    internal async Task<T?> FirstAsync<T>(
        string name, Func<DbDataReader, T> map, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
        where T : class =>
        (await ListAsync(name, map, cancellationToken, parameters).ConfigureAwait(false)).FirstOrDefault();

    internal Task<List<T>> ListAsync<T>(
        string name, Func<DbDataReader, T> map, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters) =>
        RunAsync(name, parameters, command => ReadAsync(command, map, cancellationToken), cancellationToken);

    /// <summary>Runs work in one transaction and retries it when the database reports a deadlock or a busy lock.</summary>
    internal Task<T> TransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken) =>
        connection.TransactionAsync(_ => work(), new TransactionOptions(Attempts: 3), cancellationToken);

    private static async Task<List<T>> ReadAsync<T>(DbCommand command, Func<DbDataReader, T> map, CancellationToken cancellationToken)
    {
        List<T> rows = [];
        var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await using var readerLifetime = reader.ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            rows.Add(map(reader));
        return rows;
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "The text comes from an embedded file and every value is bound as a parameter.")]
    private Task<T> RunAsync<T>(
        string name, (string Name, object? Value)[] parameters, Func<DbCommand, Task<T>> run, CancellationToken cancellationToken) =>
        connection.WithRawConnectionAsync(async (open, transaction, _) =>
        {
            var command = open.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = Text(connection.Driver.Name, name);
                command.Transaction = transaction;
                for (var index = 0; index < parameters.Length; index++)
                {
                    var parameter = command.CreateParameter();
                    connection.Driver.BindParameter(parameter, index, parameters[index].Value);
                    parameter.ParameterName = parameters[index].Name;
                    command.Parameters.Add(parameter);
                }

                return await run(command).ConfigureAwait(false);
            }
        }, cancellationToken: cancellationToken);
}
