namespace Larasharp.Framework.Queue.Workers;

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

    /// <summary>Gets a value indicating whether the worker processes jobs while the application is in maintenance mode.</summary>
    public bool Force { get; init; }
}
