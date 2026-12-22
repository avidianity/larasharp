using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Larasharp.Framework.Redis;

/// <summary>Zero-dependency System.Diagnostics traces and metrics for Redis operations.</summary>
public static class RedisTelemetry
{
    public const string ActivitySourceName = "Larasharp.Redis";
    public const string MeterName = "Larasharp.Redis";

    private static readonly ActivitySource Source = new(ActivitySourceName);
    private static readonly Meter Meter = new(MeterName);
    private static readonly Counter<long> CommandsCounter = Meter.CreateCounter<long>(
        "redis.commands", "{command}", "Number of Redis commands executed.");
    private static readonly Counter<long> ErrorsCounter = Meter.CreateCounter<long>(
        "redis.errors", "{error}", "Number of Redis command errors.");
    private static readonly Histogram<double> DurationHistogram = Meter.CreateHistogram<double>(
        "redis.duration", "ms", "Elapsed duration of Redis commands in milliseconds.");

    internal static RedisOperationScope Start(string connection, int database, string command) =>
        new(connection, database, command, Source.StartActivity($"redis {command}", ActivityKind.Client));

    internal static async Task<T> ExecuteAsync<T>(string connection, int database, string command, Func<Task<T>> operation)
    {
        using var scope = Start(connection, database, command);
        try
        {
            return await operation().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            scope.RecordFailure(ex);
            throw;
        }
    }

    internal static void Execute(string connection, int database, string command, Action operation)
    {
        using var scope = Start(connection, database, command);
        try
        {
            operation();
        }
        catch (Exception ex)
        {
            scope.RecordFailure(ex);
            throw;
        }
    }

    internal static void RecordCompleted(string connection, string command, TimeSpan duration)
    {
        var tags = BaseTags(connection, command);
        CommandsCounter.Add(1, tags);
        DurationHistogram.Record(duration.TotalMilliseconds, tags);
    }

    internal static void RecordError(string connection, string command, Exception exception)
    {
        var tags = BaseTags(connection, command);
        tags.Add("error.type", exception.GetType().Name);
        ErrorsCounter.Add(1, tags);
    }

    private static TagList BaseTags(string connection, string command) => new()
    {
        { "db.system", "redis" },
        { "redis.connection", connection },
        { "redis.command", command },
    };
}
