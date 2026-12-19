using System.Globalization;

namespace Larasharp.Framework.Notifications;

/// <summary>Formats values in the recipient's time zone.</summary>
/// <param name="Zone">The time zone.</param>
public sealed record NotificationFormat(TimeZoneInfo Zone)
{
    /// <summary>Formats a time as local date and time.</summary>
    /// <param name="value">The UTC time.</param>
    /// <returns>Text such as <c>2026-12-20 14:30</c>.</returns>
    public string DateTime(DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, Zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
