using System.Data.Common;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Larasharp.Framework.Database;

internal static class SqlStreamExecutor
{
    internal static async IAsyncEnumerable<T> StreamAsync<T>(
        Func<(DatabaseTransaction? Active, DbDataSource Source)> resolve,
        string sql,
        int parameterCount,
        Action<DbCommand> bind,
        Func<DbDataReader, T> map,
        Action<string, int, long, Exception?> notify,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        using var activity = DatabaseTelemetry.StartCommand("stream", parameterCount);
        Exception? failure = null;
        try
        {
            var (active, source) = Capture(resolve, exception => failure = exception);
            var (owned, command, reader) = await CaptureAsync(
                () => OpenStreamAsync(active, source, sql, bind, cancellationToken),
                exception => failure = exception).ConfigureAwait(false);
            try
            {
                await using (command.ConfigureAwait(false))
                await using (reader.ConfigureAwait(false))
                {
                    while (await CaptureAsync(() => reader.ReadAsync(cancellationToken), exception => failure = exception).ConfigureAwait(false))
                        yield return Capture(() => map(reader), exception => failure = exception);
                }
            }
            finally
            {
                if (owned is not null)
                    await owned.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            DatabaseTelemetry.FinishCommand(activity, "stream", Stopwatch.GetElapsedTime(started), failure);
            notify(sql, parameterCount, started, failure);
        }
    }

    private static async Task<(DbConnection?, DbCommand, DbDataReader)> OpenStreamAsync(
        DatabaseTransaction? active,
        DbDataSource source,
        string sql,
        Action<DbCommand> bind,
        CancellationToken cancellationToken)
    {
        var opened = active is null ? await source.OpenConnectionAsync(cancellationToken).ConfigureAwait(false) : null;
        try
        {
            var command = SqlCommandExecutor.CreateCommand(active?.Connection ?? opened!, active?.Transaction, sql, bind);
            try
            {
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                return (opened, command, reader);
            }
            catch
            {
                await command.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        catch
        {
            if (opened is not null)
                await opened.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<T> CaptureAsync<T>(Func<Task<T>> action, Action<Exception> onError)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            onError(exception);
            throw;
        }
    }

    private static T Capture<T>(Func<T> action, Action<Exception> onError)
    {
        try
        {
            return action();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            onError(exception);
            throw;
        }
    }
}
