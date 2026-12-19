namespace Larasharp.Platform.Jobs;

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

/// <summary>Worker settings matching the options of Laravel's <c>queue:work</c>.</summary>
public sealed record WorkerOptions
{
    /// <summary>Gets the connection name, or null for the default connection.</summary>
    public string? Connection { get; init; }

    /// <summary>Gets the queues to poll in priority order, or empty for the connection default.</summary>
    public IReadOnlyList<string> Queues { get; init; } = [];

    /// <summary>Gets the default maximum attempts. Zero means unlimited.</summary>
    public int Tries { get; init; } = 1;

    /// <summary>Gets the default delays between attempts.</summary>
    public IReadOnlyList<TimeSpan> Backoff { get; init; } = [TimeSpan.Zero];

    /// <summary>Gets the default attempt timeout. It must stay below the connection's retry_after.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Gets how long to wait when no job is available.</summary>
    public TimeSpan Sleep { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Gets the pause after each job.</summary>
    public TimeSpan Rest { get; init; } = TimeSpan.Zero;

    /// <summary>Gets the number of jobs after which the worker stops, or zero for no limit.</summary>
    public int MaxJobs { get; init; }

    /// <summary>Gets the running time after which the worker stops, or zero for no limit.</summary>
    public TimeSpan MaxTime { get; init; } = TimeSpan.Zero;

    /// <summary>Gets a value indicating whether the worker stops when the queues are empty.</summary>
    public bool StopWhenEmpty { get; init; }
}

/// <summary>Why a worker loop stopped.</summary>
public enum WorkerStop
{
    /// <summary>Shutdown was requested through the cancellation token.</summary>
    Cancelled,

    /// <summary>A restart signal newer than the worker's start was found.</summary>
    Restart,

    /// <summary>The queues were empty and <see cref="WorkerOptions.StopWhenEmpty"/> was set.</summary>
    Empty,

    /// <summary>The job or time limit was reached.</summary>
    Limit,

    /// <summary>A job ignored its timeout; the process must exit so the reservation can expire.</summary>
    TimedOut,
}
