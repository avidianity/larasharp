namespace Larasharp.Framework.Scheduling;

internal static partial class ScheduleLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to prune expired scheduler locks and counters")]
    public static partial void SchedulePruneFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to schedule {Name} at {Minute}")]
    public static partial void ScheduleFailed(ILogger logger, string name, DateTimeOffset minute, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Scheduled {Name} at {Minute}")]
    public static partial void Scheduled(ILogger logger, string name, DateTimeOffset minute);

    [LoggerMessage(Level = LogLevel.Information, Message = "Skipped {Name} at {Minute}: {Reason}")]
    public static partial void Skipped(ILogger logger, string name, DateTimeOffset minute, string reason);
}
