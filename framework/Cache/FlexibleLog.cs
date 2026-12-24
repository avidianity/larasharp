namespace Larasharp.Framework.Cache;

internal static partial class FlexibleLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Background refresh of cache key {Key} failed.")]
    internal static partial void RefreshFailed(ILogger logger, string key, Exception exception);
}
