namespace Larasharp.Framework.Http.Contracts;

/// <summary>Immutable representation of an outgoing HTTP cookie and its attributes.</summary>
public sealed class HttpCookie
{
    public const int MaxNameAndValueBytes = 4096;

    public const int MaxAttributeValueBytes = 1024;

    public HttpCookie(
        string name,
        string value,
        DateTimeOffset? expires = null,
        TimeSpan? maxAge = null,
        string path = "/",
        string? domain = null,
        bool secure = true,
        bool httpOnly = true,
        SameSiteMode sameSite = SameSiteMode.Lax,
        bool isDeletion = false)
    {
        CookieValidator.ValidateName(name);
        CookieValidator.ValidateValue(value);
        CookieValidator.ValidatePath(path);
        CookieValidator.ValidateDomain(domain);
        CookieValidator.ValidateSameSite(sameSite, secure);
        CookieValidator.ValidatePrefix(name, path, domain, secure);

        Name = name;
        Value = value;
        Expires = expires;
        MaxAge = maxAge;
        Path = path;
        Domain = domain;
        Secure = secure;
        HttpOnly = httpOnly;
        SameSite = sameSite;
        IsDeletion = isDeletion;
    }

    public string Name { get; }

    public string Value { get; }

    public DateTimeOffset? Expires { get; }

    public TimeSpan? MaxAge { get; }

    public string Path { get; }

    public string? Domain { get; }

    public bool Secure { get; }

    public bool HttpOnly { get; }

    public SameSiteMode SameSite { get; }

    public bool IsDeletion { get; }

    /// <summary>Returns a copy of this cookie with a replacement value.</summary>
    public HttpCookie WithValue(string value) =>
        new(Name, value, Expires, MaxAge, Path, Domain, Secure, HttpOnly, SameSite, IsDeletion);

    /// <summary>Converts this cookie's attributes to ASP.NET Core <see cref="CookieOptions"/>.</summary>
    public CookieOptions ToCookieOptions() => new()
    {
        Expires = Expires,
        MaxAge = MaxAge,
        Path = Path,
        Domain = Domain,
        Secure = Secure,
        HttpOnly = HttpOnly,
        SameSite = SameSite,
    };
}
