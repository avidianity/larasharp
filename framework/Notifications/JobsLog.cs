namespace Larasharp.Framework.Notifications;

internal static partial class JobsLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Notification {Notification} via {Channel}")]
    public static partial void Notification(ILogger logger, string notification, string channel);
}
