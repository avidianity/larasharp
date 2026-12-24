using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using System.Data.Common;

namespace Larasharp.Framework.Database;

/// <summary>Transactional SQL session carrying an actor and request identity for audit and history triggers.</summary>
public sealed class SqlSession
{
    private static readonly PostgresDatabaseDriver DefaultDriver = new();
    private readonly DatabaseConnection connection;
    private readonly CancellationToken cancellation;

    private SqlSession(DatabaseConnection connection, CancellationToken cancellation)
    {
        this.connection = connection;
        this.cancellation = cancellation;
    }

    public static Task<T> RunAsync<T>(
        DbDataSource source,
        string actor,
        string requestId,
        Func<SqlSession, Task<T>> work,
        string? directory = null,
        CancellationToken cancellationToken = default) =>
        RunAsync(source, DefaultDriver, actor, requestId, work, directory, cancellationToken);

    public static async Task<T> RunAsync<T>(
        DbDataSource source,
        IDatabaseDriver driver,
        string actor,
        string requestId,
        Func<SqlSession, Task<T>> work,
        string? directory = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(driver);
        ArgumentNullException.ThrowIfNull(work);
        var context = new DatabaseSessionContext(actor, requestId);
        context.Validate();
        var db = new DatabaseConnection("session", driver, source, source, sticky: true, directory, ownsSources: false);
        await using (db.ConfigureAwait(false))
        {
            var session = new SqlSession(db, cancellationToken);
            return await db.WithContextAsync(context, _ => work(session), cancellationToken).ConfigureAwait(false);
        }
    }

    public Task<int> ExecuteAsync(string name, params (string Name, object? Value)[] parameters) =>
        connection.ExecuteFileAsync(name, parameters, cancellation);

    public Task<IReadOnlyList<T>> QueryAsync<T>(string name, Func<DbDataReader, T> map, params (string Name, object? Value)[] parameters) =>
        connection.QueryFileAsync(name, map, parameters, cancellation);

    public Task<int> ExecuteAsync(SqlQuery query) =>
        connection.ExecuteAsync(query, cancellation);

    public Task<IReadOnlyList<T>> QueryAsync<T>(SqlQuery query, Func<DbDataReader, T> map) =>
        connection.QueryAsync(query, map, cancellation);

    internal Task<int> ExecuteTextAsync(string sql) =>
        connection.ExecuteAsync(SqlQuery.Raw(sql), cancellation);

    internal static string ReadQuery(string queriesDirectory, string driver, string name) =>
        SqlFileCatalog.Read(queriesDirectory, driver, name);
}
