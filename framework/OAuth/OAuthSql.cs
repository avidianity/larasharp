using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using System.Data.Common;

namespace Larasharp.Framework.OAuth;

/// <summary>Runs the SQL files of this package on the connection of the current scope.</summary>
internal sealed class OAuthSql(IDatabaseConnection connection)
{
    private const string Prefix = "Larasharp.Framework.OAuth.Sql";
    private readonly EmbeddedSql sql = new(connection, typeof(OAuthSql).Assembly, Prefix);

    internal IDatabaseConnection Connection => connection;

    internal static string Text(string driver, string name) => EmbeddedSql.Text(typeof(OAuthSql).Assembly, Prefix, driver, name);

    internal Task<int> ExecuteAsync(string name, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters) =>
        sql.ExecuteAsync(name, cancellationToken, parameters);

    internal Task<T?> FirstAsync<T>(
        string name, Func<DbDataReader, T> map, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
        where T : class =>
        sql.FirstAsync(name, map, cancellationToken, parameters);

    internal Task<List<T>> ListAsync<T>(
        string name, Func<DbDataReader, T> map, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters) =>
        sql.ListAsync(name, map, cancellationToken, parameters);

    /// <summary>Runs work in one transaction and retries it when the database reports a deadlock or a busy lock.</summary>
    internal Task<T> TransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken) =>
        connection.TransactionAsync(_ => work(), new TransactionOptions(Attempts: 3), cancellationToken);
}
