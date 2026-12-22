using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Queue.Contracts;

namespace Larasharp.Framework.Queue;

/// <summary>One named queue connection, like an entry in Laravel's <c>config/queue.php</c>.</summary>
/// <param name="Name">The connection name.</param>
/// <param name="Driver">The driver that stores jobs for this connection.</param>
public sealed record QueueConnection(string Name, IQueueDriver Driver)
{
    /// <summary>Gets the queue used when a dispatch names none.</summary>
    public string Queue { get; init; } = "default";

    /// <summary>Gets how long a reservation lasts before another worker may take the job.</summary>
    public TimeSpan RetryAfter { get; init; } = TimeSpan.FromSeconds(90);

    /// <summary>Gets a value indicating whether dispatches inside a transaction wait for its commit.</summary>
    public bool AfterCommit { get; init; }

    internal static QueueConnection FromServices(
        string name, IQueueDriver driver, IServiceProvider services, string envPrefix)
    {
        var config = services.GetService<IConfigRepository>();
        if (config is null)
            return new QueueConnection(name, driver);

        var queue = ReadString(config, $"queue.connections.{name}.queue", $"{envPrefix}_QUEUE") ?? "default";
        var retryAfter = ReadRetryAfter(config, $"queue.connections.{name}.retry_after", $"{envPrefix}_QUEUE_RETRY_AFTER");
        var afterCommit = ReadBool(config, $"queue.connections.{name}.after_commit", $"{envPrefix}_QUEUE_AFTER_COMMIT");

        return new QueueConnection(name, driver)
        {
            Queue = queue,
            RetryAfter = retryAfter,
            AfterCommit = afterCommit,
        };
    }

    private static string? ReadString(IConfigRepository config, string primaryKey, string envKey)
    {
        var key = config.Has(primaryKey) ? primaryKey : config.Has(envKey) ? envKey : null;
        if (key is null)
            return null;
        var value = config.String(key).Trim();
        return value.Length > 0 ? value : throw new InvalidDataException(key);
    }

    private static TimeSpan ReadRetryAfter(IConfigRepository config, string primaryKey, string envKey)
    {
        var key = config.Has(primaryKey) ? primaryKey : config.Has(envKey) ? envKey : null;
        if (key is null)
            return TimeSpan.FromSeconds(90);
        var seconds = config.Integer(key);
        return seconds > 0 ? TimeSpan.FromSeconds(seconds) : throw new InvalidDataException(key);
    }

    private static bool ReadBool(IConfigRepository config, string primaryKey, string envKey)
    {
        var key = config.Has(primaryKey) ? primaryKey : config.Has(envKey) ? envKey : null;
        return key is not null && config.Boolean(key);
    }
}
