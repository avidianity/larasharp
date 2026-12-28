using Larasharp.Framework.Queue;
using System.Collections.Frozen;
using System.Reflection;

namespace Larasharp.Framework.Notifications;

/// <summary>Who receives a notification, stored with the queued job.</summary>
/// <param name="Id">A stable recipient ID, or <see cref="AnonymousId"/> for on-demand notifications.</param>
public sealed record Recipient(string Id)
{
    private static readonly IReadOnlyDictionary<string, string> EmptyRoutes = FrozenDictionary<string, string>.Empty;

    /// <summary>Recipient identifier used for on-demand anonymous notifications.</summary>
    public const string AnonymousId = "anonymous";

    /// <summary>Default <see cref="Type"/> used when no recipient type is specified.</summary>
    public const string DefaultType = "recipient";

    /// <summary>Gets the stable recipient type stored alongside <see cref="Id"/>.</summary>
    public string Type { get; init; } = DefaultType;

    /// <summary>Gets the email address for the <c>mail</c> channel.</summary>
    public string? Email { get; init; }

    /// <summary>Gets the phone number for the <c>text</c> channel.</summary>
    public string? Phone { get; init; }

    /// <summary>Gets the IANA time zone used to render dates and times.</summary>
    public string TimeZone { get; init; } = "UTC";

    /// <summary>Gets optional per-channel route overrides (for custom channels or on-demand notifications).</summary>
    public IReadOnlyDictionary<string, string> Routes { get; init; } = EmptyRoutes;

    /// <summary>Gets a value indicating whether this recipient represents an anonymous on-demand target.</summary>
    public bool IsAnonymous => string.Equals(Id, AnonymousId, StringComparison.Ordinal);

    /// <summary>Returns the stable recipient type name for <typeparamref name="T"/>.</summary>
    public static string TypeOf<T>() => TypeOf(typeof(T));

    /// <summary>Returns the stable recipient type name for <paramref name="type"/>.</summary>
    public static string TypeOf(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.GetCustomAttribute<RecipientTypeAttribute>(inherit: false)?.Name
            ?? JobRegistry.NameOf(type);
    }

    /// <summary>Creates a recipient for <typeparamref name="T"/> using its stable <see cref="Type"/>.</summary>
    public static Recipient For<T>(string id) => new(id) { Type = TypeOf<T>() };

    /// <summary>Resolves the delivery route for <paramref name="channel"/>, checking <see cref="Routes"/> before built-in fields.</summary>
    public string? RouteFor(string channel)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        if (Routes.TryGetValue(channel, out var route) && !string.IsNullOrWhiteSpace(route))
            return route;
        return channel switch
        {
            Notification.Mail => Email,
            Notification.Text => Phone,
            Notification.Database => IsAnonymous ? null : Id,
            _ => null,
        };
    }

    /// <inheritdoc />
    public bool Equals(Recipient? other) =>
        other is not null
        && string.Equals(Type, other.Type, StringComparison.Ordinal)
        && string.Equals(Id, other.Id, StringComparison.Ordinal)
        && string.Equals(Email, other.Email, StringComparison.Ordinal)
        && string.Equals(Phone, other.Phone, StringComparison.Ordinal)
        && string.Equals(TimeZone, other.TimeZone, StringComparison.Ordinal)
        && Routes.Count == other.Routes.Count
        && Routes.All(pair => other.Routes.TryGetValue(pair.Key, out var value) && string.Equals(pair.Value, value, StringComparison.Ordinal));

    /// <inheritdoc />
    public override int GetHashCode() =>
        HashCode.Combine(
            StringComparer.Ordinal.GetHashCode(Type),
            StringComparer.Ordinal.GetHashCode(Id),
            Email is null ? 0 : StringComparer.Ordinal.GetHashCode(Email),
            Phone is null ? 0 : StringComparer.Ordinal.GetHashCode(Phone),
            StringComparer.Ordinal.GetHashCode(TimeZone),
            Routes.Count);
}
