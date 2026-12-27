using Larasharp.Framework.Queue.Workers;

namespace Larasharp.Framework.Queue;

internal static partial class JobsLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Processed {Job} {Id} on {Queue} in attempt {Attempt}")]
    public static partial void Processed(ILogger logger, string job, Guid id, string queue, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Skipped post-processing for {Job} {Id} on {Queue} (attempt {Attempt}): reservation ownership was lost")]
    public static partial void LostOwnership(ILogger logger, string job, Guid id, string queue, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Released {Job} {Id} after attempt {Attempt} for {Delay}")]
    public static partial void Released(ILogger logger, string job, Guid id, int attempt, TimeSpan delay, Exception? exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Postponed {Job} {Id} for {Delay} without counting an attempt: {Reason}")]
    public static partial void Postponed(ILogger logger, string job, Guid id, TimeSpan delay, string? reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed {Job} {Id} after attempt {Attempt}")]
    public static partial void Failed(ILogger logger, string job, Guid id, int attempt, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Timed out {Job} {Id}; the worker stops so the reservation can expire")]
    public static partial void TimedOut(ILogger logger, string job, Guid id);

    [LoggerMessage(Level = LogLevel.Error, Message = "Worker error on connection {Connection}")]
    public static partial void WorkerError(ILogger logger, string connection, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Worker stopped: {Reason}")]
    public static partial void Stopped(ILogger logger, WorkerStop reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to prune expired scheduler locks and counters")]
    public static partial void SchedulePruneFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to schedule {Name} at {Minute}")]
    public static partial void ScheduleFailed(ILogger logger, string name, DateTimeOffset minute, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Scheduled {Name} at {Minute}")]
    public static partial void Scheduled(ILogger logger, string name, DateTimeOffset minute);

    [LoggerMessage(Level = LogLevel.Information, Message = "Skipped {Name} at {Minute}: {Reason}")]
    public static partial void Skipped(ILogger logger, string name, DateTimeOffset minute, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Notification {Notification} via {Channel}")]
    public static partial void Notification(ILogger logger, string notification, string channel);
}
