using Larasharp.Framework.Configuration.Contracts;

namespace Larasharp.Framework.Configuration;

public sealed record AppOptions(string Name, string Environment) : ISettings<AppOptions>
{
    public bool Debug { get; init; }
    public bool MultiServer { get; init; }
    public string MaintenanceDriver { get; init; } = "file";
    public Uri? Url { get; init; }
    public string Timezone { get; init; } = "UTC";
    public string Locale { get; init; } = "en";
    public string FallbackLocale { get; init; } = "en";

    /// <summary>
    /// Gets the name of this installation among several that share a database or Redis, or an empty string for a single one.
    /// It comes from <c>APP_INSTANCE</c> only, so code that replaces these options cannot lose it.
    /// </summary>
    public string Instance { get; internal init; } = "";

    /// <summary>Gets the start of the keys that belong to this installation alone.</summary>
    internal string KeyScope => Instance.Length == 0 ? $"{Name}:{Environment}" : $"{Name}:{Environment}@{Instance}";

    public bool IsLocal => Environment == "local";
    public bool IsTesting => Environment == "testing";
    public bool IsStaging => Environment == "staging";
    public bool IsProduction => Environment == "production";

    public bool IsEnvironment(params string[] environments)
    {
        ArgumentNullException.ThrowIfNull(environments);
        return environments.Any(env => string.Equals(Environment, env, StringComparison.OrdinalIgnoreCase));
    }

    public static string Section => "app";

    public static AppOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        var timezone = env.String("APP_TIMEZONE", "UTC");
        if (timezone != "UTC" && !TryFindTimeZone(timezone))
            throw new InvalidDataException("APP_TIMEZONE");
        var address = env.OptionalString("APP_URL");
        Uri? url = null;
        if (address is not null && (!Uri.TryCreate(address, UriKind.Absolute, out url)
            || url.Scheme is not ("http" or "https") || url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0))
            throw new InvalidDataException("APP_URL");
        return new(env.String("APP_NAME", ""), env.String("APP_ENV", ""))
        {
            Debug = env.Bool("APP_DEBUG", false),
            MultiServer = env.Bool("APP_MULTI_SERVER", false),
            MaintenanceDriver = env.String("MAINTENANCE_DRIVER", "file"),
            Url = url,
            Timezone = timezone,
            Locale = env.String("APP_LOCALE", "en"),
            FallbackLocale = env.String("APP_FALLBACK_LOCALE", "en"),
            Instance = ReadInstance(env),
        };
    }

    public void Check(IServiceProvider services)
    {
        if (string.IsNullOrWhiteSpace(Name))
            throw SettingsError.Missing("APP_NAME");
        if (string.IsNullOrWhiteSpace(Environment))
            throw SettingsError.Missing("APP_ENV");
        if (Environment is not ("local" or "testing" or "staging" or "production"))
            throw new InvalidDataException("APP_ENV");
        if (!IsMaintenanceDriver(MaintenanceDriver))
            throw new InvalidDataException("MAINTENANCE_DRIVER");
    }

    internal static bool IsMaintenanceDriver(string name) => name is "file" or "cache";

    private static string ReadInstance(Env env)
    {
        const string key = "APP_INSTANCE";
        var value = env.OptionalString(key) ?? "";
        var valid = value.Length == 0
            || (value.Length is >= 2 and <= 31 && char.IsAsciiLetterLower(value[0])
                && value.All(static character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character == '-'));
        return valid ? value : throw new InvalidDataException(key);
    }

    private static bool TryFindTimeZone(string id)
    {
        try
        {
            _ = TimeZoneInfo.FindSystemTimeZoneById(id);
            return true;
        }
        catch (TimeZoneNotFoundException)
        {
            return false;
        }
        catch (InvalidTimeZoneException)
        {
            return false;
        }
    }
}
