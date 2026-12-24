namespace Larasharp.Framework.Broadcasting.Server;

internal static partial class BroadcastServerLog
{
    internal static void LogMessageHandlingFailed(ILogger? logger, string socketId, Exception error)
    {
        if (logger is not null)
            MessageHandlingFailed(logger, socketId, error);
    }

    internal static void LogPresenceSnapshotFailed(ILogger? logger, string socketId, string channelName, Exception error)
    {
        if (logger is not null)
            PresenceSnapshotFailed(logger, socketId, channelName, error);
    }

    internal static void LogSubscribeFailed(ILogger? logger, Exception error)
    {
        if (logger is not null)
            BackplaneSubscribeFailed(logger, error);
    }

    internal static void LogSubscribeRecovered(ILogger? logger)
    {
        if (logger is not null)
            BackplaneSubscribeRecovered(logger);
    }

    internal static void LogSubscribeTimedOut(ILogger? logger)
    {
        if (logger is not null)
            BackplaneSubscribeTimedOut(logger);
    }

    internal static void LogUnsubscribeFailed(ILogger? logger, Exception error)
    {
        if (logger is not null)
            BackplaneUnsubscribeFailed(logger, error);
    }

    internal static void LogPublishFailed(ILogger? logger, string eventName, Exception error)
    {
        if (logger is not null)
            BackplanePublishFailed(logger, eventName, error);
    }

    internal static void LogPresencePublishDropped(ILogger? logger, string eventName, long droppedCount)
    {
        if (logger is not null)
            BackplanePresencePublishDropped(logger, eventName, droppedCount);
    }

    internal static void LogWhisperPublishDropped(ILogger? logger, string eventName, long droppedCount)
    {
        if (logger is not null)
            BackplaneWhisperPublishDropped(logger, eventName, droppedCount);
    }

    internal static void LogPresenceFlushTimedOut(ILogger? logger, int remaining)
    {
        if (logger is not null)
            BackplanePresenceFlushTimedOut(logger, remaining);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to subscribe to broadcast backplane; will retry in background.")]
    private static partial void BackplaneSubscribeFailed(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Information, Message = "Recovered broadcast backplane subscription.")]
    private static partial void BackplaneSubscribeRecovered(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Timed out subscribing to broadcast backplane; continuing without blocking connections.")]
    private static partial void BackplaneSubscribeTimedOut(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to unsubscribe from broadcast backplane during shutdown.")]
    private static partial void BackplaneUnsubscribeFailed(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to publish broadcast event [{EventName}] to backplane.")]
    private static partial void BackplanePublishFailed(ILogger logger, string eventName, Exception error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropped presence backplane event [{EventName}]; {DroppedCount} presence events dropped at pending safety limit.")]
    private static partial void BackplanePresencePublishDropped(ILogger logger, string eventName, long droppedCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropped client whisper backplane event [{EventName}]; {DroppedCount} whisper events dropped because the whisper publish queue was full.")]
    private static partial void BackplaneWhisperPublishDropped(ILogger logger, string eventName, long droppedCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Timed out flushing queued presence backplane events during shutdown; {RemainingCount} events dropped.")]
    private static partial void BackplanePresenceFlushTimedOut(ILogger logger, int remainingCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to handle WebSocket frame for socket [{SocketId}].")]
    private static partial void MessageHandlingFailed(ILogger logger, string socketId, Exception error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to build presence snapshot for socket [{SocketId}] on channel [{ChannelName}].")]
    private static partial void PresenceSnapshotFailed(ILogger logger, string socketId, string channelName, Exception error);
}
