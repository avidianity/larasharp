using Larasharp.Framework.Database.Contracts;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Larasharp.Framework.Database;

/// <summary>Runs the SQL files that a package embeds for a database driver.</summary>
/// <param name="driver">The driver that names the folder and binds the parameters.</param>
/// <param name="assembly">The assembly with the embedded files.</param>
/// <param name="prefix">The start of every resource name, before the driver.</param>
/// <param name="open">Gives the work an open connection and its transaction, if it has one.</param>
internal sealed class EmbeddedSql(
    IDatabaseDriver driver,
    Assembly assembly,
    string prefix,
    Func<Func<DbConnection, DbTransaction?, Task>, CancellationToken, Task> open)
{
    /// <summary>Initializes a new instance of the <see cref="EmbeddedSql"/> class that uses the write connection.</summary>
    internal EmbeddedSql(IDatabaseConnection connection, Assembly assembly, string prefix)
        : this(connection.Driver, assembly, prefix, (work, cancellationToken) => connection.WithRawConnectionAsync(
            async (raw, transaction, _) =>
            {
                await work(raw, transaction).ConfigureAwait(false);
                return true;
            },
            cancellationToken: cancellationToken))
    {
    }

    /// <summary>Is almost 50 days. The timers of .NET and the drivers count milliseconds in 32 bits.</summary>
    internal static readonly TimeSpan LongestLimit = TimeSpan.FromSeconds(uint.MaxValue / 1000);

    /// <summary>Gets the longest time for one statement, or null for the limit of the connection.</summary>
    private TimeSpan? Limit { get; init; }

    /// <summary>Returns the same SQL files with another limit for each statement.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The limit is not positive, or longer than <see cref="LongestLimit"/>.</exception>
    internal EmbeddedSql WithLimit(TimeSpan limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(limit, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, LongestLimit);
        return new EmbeddedSql(driver, assembly, prefix, open) { Limit = limit };
    }

    internal static string Text(Assembly assembly, string prefix, string driver, string name)
    {
        var normalized = SqlFileCatalog.NormalizeDriver(driver, nameof(driver));
        SqlFileCatalog.ValidateSegment(name, "Expected a query name.", nameof(name));
        return SqlFileCatalog.ReadEmbedded(assembly, $"{prefix}.{normalized}.{name}.sql", name);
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
    private async Task<T> RunAsync<T>(
        string name, (string Name, object? Value)[] parameters, Func<DbCommand, Task<T>> run, CancellationToken cancellationToken)
    {
        T result = default!;
        await open(async (connection, transaction) =>
        {
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = Text(assembly, prefix, driver.Name, name);
                command.Transaction = transaction;
                if (Limit is { } limit)
                    command.CommandTimeout = (int)Math.Ceiling(limit.TotalSeconds);
                for (var index = 0; index < parameters.Length; index++)
                {
                    var parameter = command.CreateParameter();
                    driver.BindParameter(parameter, index, parameters[index].Value);
                    parameter.ParameterName = parameters[index].Name;
                    command.Parameters.Add(parameter);
                }

                result = await run(command).ConfigureAwait(false);
            }
        }, cancellationToken).ConfigureAwait(false);
        return result;
    }
}
