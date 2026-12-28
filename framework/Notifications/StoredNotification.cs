using Larasharp.Framework.Support;
using System.Text.Json;

namespace Larasharp.Framework.Notifications;

/// <summary>A notification persisted by an <see cref="Contracts.INotificationStore"/>.</summary>
public sealed record StoredNotification(
    Ulid Id,
    string RecipientType,
    string RecipientId,
    string Type,
    string Data,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReadAt = null)
{
    /// <summary>Truncates a timestamp to whole microseconds so memory and database stores agree on ordering.</summary>
    public static DateTimeOffset TruncateToMicroseconds(DateTimeOffset value) =>
        new(value.Ticks - (value.Ticks % TimeSpan.TicksPerMicrosecond), value.Offset);

    /// <summary>Returns a copy with <see cref="CreatedAt"/> and <see cref="ReadAt"/> truncated to whole microseconds.</summary>
    public StoredNotification NormalizeTimestamps() => this with
    {
        CreatedAt = TruncateToMicroseconds(CreatedAt),
        ReadAt = ReadAt is { } readAt ? TruncateToMicroseconds(readAt) : null,
    };

    /// <summary>Validates recipient fields, notification type, and JSON payload.</summary>
    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(RecipientType);
        ArgumentException.ThrowIfNullOrWhiteSpace(RecipientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(Type);
        ArgumentNullException.ThrowIfNull(Data);
        try
        {
            using var _ = JsonDocument.Parse(Data);
        }
        catch (JsonException error)
        {
            throw new ArgumentException("Notification data must be valid JSON.", nameof(Data), error);
        }
    }
}
