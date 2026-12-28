using Larasharp.Framework.Configuration.Contracts;

namespace Larasharp.Framework.Configuration;

public sealed record AppOptions(string Name, string Environment) : ISettings<AppOptions>
{
    public bool Debug { get; init; }
    public bool MultiServer { get; init; }
    internal const string DefaultMaintenanceDriver = "file";
    public string MaintenanceDriver { get; init; } = DefaultMaintenanceDriver;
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
    public string KeyScope => Instance.Length == 0 ? $"{Name}:{Environment}" : $"{Name}:{Environment}@{Instance}";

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

    /// <summary>Reads the configured name, or the untrimmed process value when there is no host.</summary>
    public static string? ReadEnvironment(Env? env = null) => Env.FromStoreOrProcess("APP_ENV", env);

    public static AppOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        var timezone = env.String("APP_TIMEZONE", "UTC");
        if (timezone != "UTC" && !TryFindTimeZone(timezone))
            throw SettingsError.Invalid("APP_TIMEZONE");
        var url = ReadUrl(env);
        return new(env.String("APP_NAME", ""), ReadEnvironment(env) ?? "")
        {
            Debug = env.Bool("APP_DEBUG", false),
            MultiServer = env.Bool("APP_MULTI_SERVER", false),
            MaintenanceDriver = env.String("MAINTENANCE_DRIVER", DefaultMaintenanceDriver),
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
            throw SettingsError.Invalid("APP_ENV");
        if (services.GetService<DriverCatalog>() is not null)
            services.CheckDriver<IMaintenanceMode>("MAINTENANCE_DRIVER", MaintenanceDriver);
        else if (!ConfigurationServiceProvider.StandaloneModes.Contains(MaintenanceDriver, StringComparer.Ordinal))
            throw SettingsError.Invalid("MAINTENANCE_DRIVER");
    }

    private static Uri? ReadUrl(Env env)
    {
        Uri? url;
        try
        {
            url = env.OptionalUri("APP_URL");
        }
        catch (InvalidDataException error)
        {
            throw SettingsError.Invalid("APP_URL", error);
        }
        if (url is not null && (url.Scheme is not ("http" or "https") || url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0))
            throw SettingsError.Invalid("APP_URL");
        return url;
    }

    private static string ReadInstance(Env env)
    {
        const string key = "APP_INSTANCE";
        var value = env.OptionalString(key) ?? "";
        var valid = value.Length == 0
            || (value.Length is >= 2 and <= 31 && char.IsAsciiLetterLower(value[0])
                && value.All(static character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character == '-'));
        return valid ? value : throw SettingsError.Invalid(key);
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
