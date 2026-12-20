using Dapper;
using Npgsql;

namespace Larasharp.Framework.Database;

public sealed class SqlSession
{
    private readonly NpgsqlConnection connection;
    private readonly NpgsqlTransaction transaction;
    private readonly CancellationToken cancellation;
    private readonly string queries;

    private SqlSession(NpgsqlConnection connection, NpgsqlTransaction transaction, string directory, CancellationToken cancellation)
    {
        this.connection = connection;
        this.transaction = transaction;
        this.cancellation = cancellation;
        queries = Path.Combine(directory, "queries");
    }

    public static async Task<T> RunAsync<T>(NpgsqlDataSource source, string actor, string requestId,
        Func<SqlSession, Task<T>> work, string? directory = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        var nested = ReferenceEquals(DatabaseTransaction.Current?.DataSource, source);
        T result = default!;
        await DatabaseTransaction.RunAsync(source, async current =>
        {
            var session = new SqlSession(current.Connection, current.Transaction,
                directory ?? Path.Combine(AppContext.BaseDirectory, "database"), cancellationToken);
            var previous = nested ? await session.ReadContextAsync().ConfigureAwait(false) : default;
            await session.ExecuteAsync("context", new { actor, requestId }).ConfigureAwait(false);
            result = await work(session).ConfigureAwait(false);
            if (nested)
                await session.ExecuteAsync("context", new { previous.Actor, previous.RequestId }).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        return result;
    }

    public Task<int> ExecuteAsync(string name, object? parameters = null) =>
        ExecuteTextAsync(Read(name), parameters);

    public Task<IEnumerable<T>> QueryAsync<T>(string name, object? parameters = null) =>
        connection.QueryAsync<T>(Command(Read(name), parameters));

    internal Task<int> ExecuteTextAsync(string sql, object? parameters = null) =>
        connection.ExecuteAsync(Command(sql, parameters));

    private Task<(string? Actor, string? RequestId)> ReadContextAsync() =>
        connection.QuerySingleAsync<(string?, string?)>(Command(Read("current_context"), null));

    private CommandDefinition Command(string sql, object? parameters) =>
        new(sql, parameters, transaction, cancellationToken: cancellation);

    private string Read(string name) => ReadQuery(queries, name);

    internal static string ReadQuery(string queriesDirectory, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (Path.GetFileName(name) != name)
            throw new ArgumentException("Expected a query name.", nameof(name));
        var file = Path.Combine(queriesDirectory, name + ".sql");
        if (File.Exists(file))
            return File.ReadAllText(file);
        using var stream = typeof(SqlSession).Assembly.GetManifestResourceStream($"Larasharp.Framework.Database.Queries.{name}.sql")
            ?? throw new FileNotFoundException($"SQL query '{name}' was not found.", file);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
