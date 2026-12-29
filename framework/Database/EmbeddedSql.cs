using Larasharp.Framework.Database.Contracts;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Database;

/// <summary>
/// Runs the SQL files that a package embeds for one database driver. <see cref="PackageSqlFiles"/> and <see cref="PackageSql"/> create it.
/// A file names its parameters, as in <c>@key</c>, and may leave out a parameter that its database does not need.
/// </summary>
public sealed class EmbeddedSql
{
    /// <summary>Is almost 50 days. The timers of .NET and the drivers count milliseconds in 32 bits.</summary>
    internal static readonly TimeSpan LongestLimit = TimeSpan.FromSeconds(uint.MaxValue / 1000);

    /// <summary>Checks whether the driver recognizes a connection failure or a temporary refusal.</summary>
    public bool IsUnavailable(Exception exception) =>
        driver.IsTransientFailure(exception) || driver.DescribeConnectionFailure(exception) is not null;

    private readonly PackageSql files;
    private readonly IDatabaseDriver driver;
    private readonly Func<Func<DbConnection, DbTransaction?, Task>, TimeSpan?, CancellationToken, Task> open;

    /// <summary>Initializes a new instance of the <see cref="EmbeddedSql"/> class that decides itself where each statement runs.</summary>
    /// <param name="files">The files of the package for the driver.</param>
    /// <param name="driver">The driver that binds the parameters.</param>
    /// <param name="open">Gives the work an open connection and its transaction, if it has one. It also gets the limit of the statement, for its own waits.</param>
    internal EmbeddedSql(PackageSql files, IDatabaseDriver driver, Func<Func<DbConnection, DbTransaction?, Task>, TimeSpan?, CancellationToken, Task> open)
    {
        this.files = files;
        this.driver = driver;
        this.open = open;
    }

    /// <summary>Initializes a new instance of the <see cref="EmbeddedSql"/> class that uses the write connection.</summary>
    internal EmbeddedSql(PackageSql files, IDatabaseConnection connection)
        : this(files, connection.Driver, (work, _, cancellationToken) => connection.WithRawConnectionAsync(
            async (raw, transaction, _) =>
            {
                await work(raw, transaction).ConfigureAwait(false);
                return true;
            },
            cancellationToken: cancellationToken))
    {
    }

    /// <summary>Gets the longest time for one statement, or null for the limit of the connection.</summary>
    private TimeSpan? Limit { get; init; }

    /// <summary>Runs a file and returns the number of changed rows.</summary>
    /// <param name="name">The name of the file, without its folder and extension.</param>
    /// <param name="cancellationToken">Stops the statement.</param>
    /// <param name="parameters">The values by the name that the file uses, without the at sign.</param>
    public Task<int> ExecuteAsync(string name, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        return RunAsync(name, parameters, command => command.ExecuteNonQueryAsync(cancellationToken), cancellationToken);
    }

    /// <summary>Runs a file and returns its first row, or null when it has none.</summary>
    /// <param name="name">The name of the file, without its folder and extension.</param>
    /// <param name="map">Reads one row.</param>
    /// <param name="cancellationToken">Stops the statement.</param>
    /// <param name="parameters">The values by the name that the file uses, without the at sign.</param>
    public async Task<T?> FirstAsync<T>(
        string name, Func<DbDataReader, T> map, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
        where T : class =>
        (await ListAsync(name, map, cancellationToken, parameters).ConfigureAwait(false)).FirstOrDefault();

    /// <summary>Runs a file and returns all of its rows.</summary>
    /// <param name="name">The name of the file, without its folder and extension.</param>
    /// <param name="map">Reads one row.</param>
    /// <param name="cancellationToken">Stops the statement.</param>
    /// <param name="parameters">The values by the name that the file uses, without the at sign.</param>
    [SuppressMessage("Design", "CA1002:Do not expose generic lists", Justification = "The rows belong to the caller, which may change the list.")]
    public Task<List<T>> ListAsync<T>(
        string name, Func<DbDataReader, T> map, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(parameters);
        return RunAsync(name, parameters, command => ReadAsync(command, map, cancellationToken), cancellationToken);
    }

    /// <summary>Returns the same SQL files with another limit for each statement.</summary>
    /// <remarks>SQLite applies the limit only to lock waits. It does not interrupt a running statement. The limit does not count for opening the connection.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The limit is not positive or exceeds 4,294,967 seconds (just under 50 days).</exception>
    public EmbeddedSql WithLimit(TimeSpan limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(limit, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, LongestLimit);
        return new EmbeddedSql(files, driver, open) { Limit = limit };
    }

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
        cancellationToken.ThrowIfCancellationRequested();
        T result = default!;
        await open(async (connection, transaction) =>
        {
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = files.Read(name);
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

                try
                {
                    result = await run(command).ConfigureAwait(false);
                }
                catch (DbException error) when (files.MissingTableMessage is { } message && driver.IsMissingTable(error))
                {
                    throw new Larasharp.Framework.Console.CommandFailedException(message, error);
                }
            }
        }, Limit, cancellationToken).ConfigureAwait(false);
        return result;
    }
}
