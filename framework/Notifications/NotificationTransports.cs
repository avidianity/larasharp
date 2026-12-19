namespace Larasharp.Platform.Notifications;

/// <summary>Creates a notification transport from its configured driver name.</summary>
public static class NotificationTransports
{
    /// <summary>Creates the driver.</summary>
    /// <param name="driver"><c>log</c> or <c>array</c>.</param>
    /// <param name="logger">The log for the <c>log</c> driver.</param>
    /// <returns>The transport.</returns>
    public static INotificationTransport Create(string driver, ILogger logger) => driver switch
    {
        "log" => new LogTransport(logger),
        "array" => new ArrayTransport(),
        _ => throw new ArgumentException($"Unsupported notification driver {driver}; real delivery is not available yet.", nameof(driver)),
    };
}
