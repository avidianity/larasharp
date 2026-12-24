namespace Larasharp.Framework.Configuration;

internal static class CookieEnvironmentReader
{
    internal static CookieDefaultsOptions Read(EnvironmentValues values, string environment)
    {
        var path = ReadPath(values);
        var domain = ReadDomain(values);
        var defaultSecure = environment is not ("local" or "testing");
        var secure = values.OptionalBool("COOKIE_SECURE", fallback: defaultSecure);
        var httpOnly = values.OptionalBool("COOKIE_HTTP_ONLY", fallback: true);
        var sameSite = ReadSameSite(values);

        if (sameSite == "none" && !secure)
            throw new InvalidDataException("COOKIE_SAME_SITE");

        return new CookieDefaultsOptions
        {
            Path = path,
            Domain = domain,
            Secure = secure,
            HttpOnly = httpOnly,
            SameSite = sameSite,
        };
    }

    private static string ReadPath(EnvironmentValues values)
    {
        var path = values.OptionalString("COOKIE_PATH") ?? "/";
        if (path.Length == 0 || path[0] != '/' || HasForbiddenAttributeChars(path))
            throw new InvalidDataException("COOKIE_PATH");
        return path;
    }

    private static string? ReadDomain(EnvironmentValues values)
    {
        var domain = values.OptionalString("COOKIE_DOMAIN");
        if (domain is null)
            return null;
        if (HasForbiddenAttributeChars(domain) || domain.Any(char.IsWhiteSpace))
            throw new InvalidDataException("COOKIE_DOMAIN");
        return domain;
    }

    private static string ReadSameSite(EnvironmentValues values)
    {
        var raw = values.OptionalString("COOKIE_SAME_SITE");
        if (raw is null)
            return "lax";

        if (raw.Equals("lax", StringComparison.OrdinalIgnoreCase))
            return "lax";
        if (raw.Equals("strict", StringComparison.OrdinalIgnoreCase))
            return "strict";
        if (raw.Equals("none", StringComparison.OrdinalIgnoreCase))
            return "none";
        if (raw.Equals("unspecified", StringComparison.OrdinalIgnoreCase))
            return "unspecified";

        throw new InvalidDataException("COOKIE_SAME_SITE");
    }

    private static bool HasForbiddenAttributeChars(string value) =>
        value.Any(static ch => ch < 0x20 || ch >= 0x7F || ch == ';');
}
