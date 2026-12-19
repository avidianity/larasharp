namespace Larasharp.Framework.Queue.Workers;

/// <summary>The result of processing one reserved job.</summary>
public enum JobOutcome
{
    /// <summary>No job was available.</summary>
    None,

    /// <summary>The job succeeded and was deleted.</summary>
    Succeeded,

    /// <summary>The job was released for another attempt.</summary>
    Released,

    /// <summary>The job failed for good and was recorded.</summary>
    Failed,

    /// <summary>The job passed its timeout; the worker must stop.</summary>
    TimedOut,
}
