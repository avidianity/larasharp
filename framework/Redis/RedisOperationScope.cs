using System.Diagnostics;

namespace Larasharp.Framework.Redis;

internal sealed class RedisOperationScope : IDisposable
{
    private readonly string connection;
    private readonly string command;
    private readonly long startedAt;
    private readonly Activity? activity;
    private bool completed;

    internal RedisOperationScope(string connection, int database, string command, Activity? activity)
    {
        this.connection = connection;
        this.command = command;
        this.activity = activity;
        startedAt = Stopwatch.GetTimestamp();

        if (activity is not null)
        {
            activity.SetTag("db.system", "redis");
            activity.SetTag("db.operation.name", command);
            activity.SetTag("db.namespace", database);
            activity.SetTag("redis.connection", connection);
        }
    }

    internal void RecordFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (activity is not null)
        {
            activity.SetStatus(ActivityStatusCode.Error, exception.Message);
            activity.SetTag("error.type", exception.GetType().FullName);
        }

        RedisTelemetry.RecordError(connection, command, exception);
    }

    public void Dispose()
    {
        if (completed)
            return;
        completed = true;
        RedisTelemetry.RecordCompleted(connection, command, Stopwatch.GetElapsedTime(startedAt));
        activity?.Dispose();
    }
}
