using Larasharp.Framework.Database;
using System.Collections.Concurrent;
using System.Data.Common;
using Npgsql;

namespace Larasharp.Framework.Queue;

/// <summary>
/// Runs the SQL files embedded in this assembly with positional parameters.
/// Every query joins the ambient <see cref="DatabaseTransaction"/> when it uses the same data source.
/// </summary>
internal static class QueueSql
{
    private static readonly ConcurrentDictionary<string, string> Texts = new(StringComparer.Ordinal);

    public static string Text(string file) => Texts.GetOrAdd(file, Load);

    public static Task<int> ExecuteAsync(NpgsqlDataSource source, string name, CancellationToken cancellationToken, params object?[] values) =>
        RunAsync(source, name, values, batch => batch.ExecuteNonQueryAsync(cancellationToken), cancellationToken);

    public static Task<object?> ScalarAsync(NpgsqlDataSource source, string name, CancellationToken cancellationToken, params object?[] values) =>
        RunAsync(source, name, values, async batch =>
        {
            var value = await batch.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return value is DBNull ? null : value;
        }, cancellationToken);

    /// <summary>Reads every row of a query through a row mapper.</summary>
    public static Task<List<T>> ListAsync<T>(
        NpgsqlDataSource source, string name, Func<DbDataReader, T> map, CancellationToken cancellationToken, params object?[] values) =>
        RunAsync(source, name, values, async batch =>
        {
            var reader = await batch.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                var rows = new List<T>();
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    rows.Add(map(reader));
                return rows;
            }
        }, cancellationToken);

    public static DateTimeOffset Time(DbDataReader reader, int ordinal) =>
        new(DateTime.SpecifyKind(reader.GetDateTime(ordinal), DateTimeKind.Utc));

    public static DateTimeOffset? OptionalTime(DbDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : Time(reader, ordinal);

    private static async Task<T> RunAsync<T>(
        NpgsqlDataSource source, string name, object?[] values, Func<NpgsqlBatch, Task<T>> run, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var batch = Joined(source) is { } transaction
            ? new NpgsqlBatch(transaction.Connection, transaction.Transaction)
            : source.CreateBatch();
        await using (batch.ConfigureAwait(false))
        {
            var command = new NpgsqlBatchCommand(Text($"{name}.sql"));
            foreach (var value in values)
                command.Parameters.Add(new NpgsqlParameter { Value = value ?? DBNull.Value });
            batch.BatchCommands.Add(command);
            return await run(batch).ConfigureAwait(false);
        }
    }

    private static DatabaseTransaction? Joined(NpgsqlDataSource source) =>
        DatabaseTransaction.Current is { } current && ReferenceEquals(current.DataSource, source) ? current : null;

    private static string Load(string file)
    {
        var resource = $"Larasharp.Framework.Queue.{file}";
        using var stream = typeof(QueueSql).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Missing embedded resource {resource}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
