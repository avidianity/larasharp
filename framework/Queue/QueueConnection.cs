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
}
