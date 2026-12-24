namespace Larasharp.Framework.Configuration;

/// <summary>Default cookie attributes loaded from <c>COOKIE_*</c> environment settings.</summary>
public sealed record CookieDefaultsOptions
{
    public string Path { get; init; } = "/";
    public string? Domain { get; init; }
    public bool Secure { get; init; } = true;
    public bool HttpOnly { get; init; } = true;
    public string SameSite { get; init; } = "lax";
}
