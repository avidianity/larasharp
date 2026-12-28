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
