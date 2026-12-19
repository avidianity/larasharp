namespace Larasharp.Framework.Notifications;

/// <summary>Who receives a notification, stored with the queued job.</summary>
/// <param name="Id">A stable recipient ID.</param>
public sealed record Recipient(string Id)
{
    /// <summary>Gets the email address for the <c>mail</c> channel.</summary>
    public string? Email { get; init; }

    /// <summary>Gets the phone number for the <c>text</c> channel.</summary>
    public string? Phone { get; init; }

    /// <summary>Gets the IANA time zone used to render dates and times.</summary>
    public string TimeZone { get; init; } = "UTC";
}
