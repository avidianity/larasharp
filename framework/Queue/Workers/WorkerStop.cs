namespace Larasharp.Framework.Queue.Workers;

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

    /// <summary>A bounded command could not use the queue connection.</summary>
    ConnectionFailed,
}
