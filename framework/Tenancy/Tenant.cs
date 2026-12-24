using System.Text.RegularExpressions;

namespace Larasharp.Framework.Tenancy;

/// <summary>One tenant, stored in the central database.</summary>
/// <param name="Id">The permanent version 7 UUID.</param>
/// <param name="Code">The permanent short name, used in commands, logs, and the database name.</param>
/// <param name="Name">The display name.</param>
/// <param name="TimeZone">The IANA time zone.</param>
/// <param name="Status">The lifecycle state.</param>
/// <param name="DatabaseName">The name of the tenant's own database.</param>
public sealed partial record Tenant(
    Guid Id,
    string Code,
    string Name,
    string TimeZone,
    TenantStatus Status,
    string DatabaseName)
{
    /// <summary>Gets the first hostname that the tenant received, or null when it has none. File URLs outside of a request use it.</summary>
    public string? Hostname { get; init; }

    /// <summary>Returns whether a value is a valid tenant code: <c>^[a-z][a-z0-9-]{1,30}$</c>.</summary>
    public static bool IsValidCode(string? code) =>
        code is not null && CodePattern().IsMatch(code);

    internal static string ValidateCode(string code) =>
        IsValidCode(code)
            ? code
            : throw new ArgumentException("A tenant code has 2 to 31 lowercase letters, digits, or dashes, and starts with a letter.", nameof(code));

    internal static string StatusToString(TenantStatus status) => status switch
    {
        TenantStatus.Provisioning => "provisioning",
        TenantStatus.Active => "active",
        TenantStatus.Paused => "paused",
        TenantStatus.Closed => "closed",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown tenant status."),
    };

    internal static TenantStatus ParseStatus(string value) => value switch
    {
        "provisioning" => TenantStatus.Provisioning,
        "active" => TenantStatus.Active,
        "paused" => TenantStatus.Paused,
        "closed" => TenantStatus.Closed,
        _ => throw new InvalidDataException($"Unknown tenant status '{value}'."),
    };

    [GeneratedRegex(@"^[a-z][a-z0-9-]{1,30}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}
