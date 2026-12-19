namespace Larasharp.Framework.Queue;

/// <summary>Where and when to dispatch, like Laravel's pending dispatch options.</summary>
public sealed record DispatchOptions
{
    /// <summary>Gets the connection, or null for the default.</summary>
    public string? Connection { get; init; }

    /// <summary>Gets the queue, or null for the connection's default.</summary>
    public string? Queue { get; init; }

    /// <summary>Gets the delay before the job becomes available.</summary>
    public TimeSpan Delay { get; init; }

    /// <summary>Gets a value indicating whether to wait for the ambient transaction's commit, overriding the connection.</summary>
    public bool? AfterCommit { get; init; }
}
