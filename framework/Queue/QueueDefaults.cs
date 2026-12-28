using Larasharp.Framework.Configuration;
using Larasharp.Framework.Queue.Contracts;

namespace Larasharp.Framework.Queue;

/// <summary>Dispatch and reservation defaults for a named queue connection.</summary>
public sealed record QueueDefaults(string Queue = "default", int RetryAfter = 90, bool AfterCommit = false)
{
    public static QueueDefaults Read(Env env, string prefix)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new(env.String($"{prefix}_QUEUE", "default"), env.Int($"{prefix}_QUEUE_RETRY_AFTER", 90),
            env.Bool($"{prefix}_QUEUE_AFTER_COMMIT", false));
    }

    public void Check(string prefix)
    {
        if (string.IsNullOrWhiteSpace(Queue))
            throw SettingsError.Missing($"{prefix}_QUEUE");
        if (RetryAfter <= 0)
            throw SettingsError.Of($"{prefix}_QUEUE_RETRY_AFTER", "must be positive.");
    }

    public QueueConnection Create(string name, IQueueDriver driver, string prefix)
    {
        Check(prefix);
        return new(name, driver)
        {
            Queue = Queue.Trim(),
            RetryAfter = TimeSpan.FromSeconds(RetryAfter),
            AfterCommit = AfterCommit,
        };
    }
}
