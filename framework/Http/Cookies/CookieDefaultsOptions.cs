using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;

namespace Larasharp.Framework.Http.Cookies;

/// <summary>Default cookie attributes loaded from <c>COOKIE_*</c> environment settings.</summary>
public sealed record CookieDefaultsOptions : ISettings<CookieDefaultsOptions>
{
    public static string Section => "cookies";

    public string Path { get; init; } = "/";
    public string? Domain { get; init; }
    /// <summary>
    /// Configured <c>Secure</c> attribute, or <see langword="null"/> to use the environment default.
    /// Code that injects <see cref="CookieDefaultsOptions"/> should call <see cref="EffectiveSecure(string?)"/> instead of reading this property directly.
    /// </summary>
    public bool? Secure { get; init; }
    public bool HttpOnly { get; init; } = true;
    public string SameSite { get; init; } = "lax";

    public static CookieDefaultsOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new CookieDefaultsOptions
        {
            Path = env.String("COOKIE_PATH", "/"),
            Domain = env.OptionalString("COOKIE_DOMAIN"),
            Secure = env.OptionalBool("COOKIE_SECURE"),
            HttpOnly = env.Bool("COOKIE_HTTP_ONLY", defaultValue: true),
            SameSite = NormalizeSameSite(env.String("COOKIE_SAME_SITE", "lax")),
        };
    }

    public void Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        ValidatePath(Path);
        ValidateDomain(Domain);
        var sameSite = ValidateSameSite(SameSite);
        if (sameSite == "none" && !EffectiveSecure(ResolveEnvironment(services)))
            throw new InvalidDataException("COOKIE_SAME_SITE");
    }

    /// <summary>Returns the effective <c>Secure</c> flag for <paramref name="environment"/>.</summary>
    public bool EffectiveSecure(string? environment) =>
        Secure ?? environment is not ("local" or "testing");

    internal static string? ResolveEnvironment(IServiceProvider services) =>
        services.GetService<AppOptions>()?.Environment
        ?? services.GetService<ApplicationOptions>()?.App.Environment
        ?? services.GetService<SettingsStore>()?.CreateEnv().OptionalString("APP_ENV");

    internal CookieDefaultsOptions ForEnvironment(string? environment) =>
        this with { Secure = EffectiveSecure(environment) };

    private static void ValidatePath(string path)
    {
        if (string.IsNullOrEmpty(path) || path[0] != '/' || HasForbiddenAttributeChars(path))
            throw new InvalidDataException("COOKIE_PATH");
    }

    private static void ValidateDomain(string? domain)
    {
        if (domain is null)
            return;
        if (HasForbiddenAttributeChars(domain) || domain.Any(char.IsWhiteSpace))
            throw new InvalidDataException("COOKIE_DOMAIN");
    }

    private static string NormalizeSameSite(string sameSite)
    {
        if (sameSite.Equals("lax", StringComparison.OrdinalIgnoreCase))
            return "lax";
        if (sameSite.Equals("strict", StringComparison.OrdinalIgnoreCase))
            return "strict";
        if (sameSite.Equals("none", StringComparison.OrdinalIgnoreCase))
            return "none";
        if (sameSite.Equals("unspecified", StringComparison.OrdinalIgnoreCase))
            return "unspecified";

        return sameSite;
    }

    private static string ValidateSameSite(string sameSite)
    {
        var normalized = NormalizeSameSite(sameSite);
        return normalized is "lax" or "strict" or "none" or "unspecified"
            ? normalized
            : throw new InvalidDataException("COOKIE_SAME_SITE");
    }

    private static bool HasForbiddenAttributeChars(string value) =>
        value.Any(static ch => ch < 0x20 || ch >= 0x7F || ch == ';');
}
