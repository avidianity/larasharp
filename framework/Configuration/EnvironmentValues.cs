using System.Collections.Frozen;
using System.Globalization;

namespace Larasharp.Framework.Configuration;

internal sealed class EnvironmentValues(IDictionary<string, string> data)
{
    internal Dictionary<string, string> Display { get; } = new(StringComparer.Ordinal);
    internal IReadOnlyDictionary<string, string> Raw { get; } = data.ToFrozenDictionary(StringComparer.Ordinal);

    internal AppOptions ReadApp()
    {
        var timezone = OptionalString("APP_TIMEZONE") ?? "UTC";
        if (timezone != "UTC" && !TryFindTimeZone(timezone))
            throw new InvalidDataException("APP_TIMEZONE");
        return new(Get("APP_NAME"), Choice("APP_ENV", "local", "testing", "staging", "production"))
        {
            Debug = OptionalBool("APP_DEBUG", fallback: false),
            MultiServer = OptionalBool("APP_MULTI_SERVER", fallback: false),
            MaintenanceDriver = Has("MAINTENANCE_DRIVER") ? Choice("MAINTENANCE_DRIVER", "file", "cache") : "file",
            Url = Has("APP_URL") ? Endpoint("APP_URL") : null,
            Timezone = timezone,
            Locale = OptionalString("APP_LOCALE") ?? "en",
            FallbackLocale = OptionalString("APP_FALLBACK_LOCALE") ?? "en",
            Instance = ReadInstance(),
        };
    }

    private string ReadInstance()
    {
        const string key = "APP_INSTANCE";
        var value = OptionalString(key) ?? "";
        var valid = value.Length == 0
            || (value.Length is >= 2 and <= 31 && char.IsAsciiLetterLower(value[0])
                && value.All(static character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character == '-'));
        return valid ? value : throw new InvalidDataException(key);
    }

    internal DatabaseOptions ReadDatabase(string? basePath = null) => DatabaseEnvironmentReader.Read(this, basePath);

    internal CookieDefaultsOptions ReadCookies(string environment) => CookieEnvironmentReader.Read(this, environment);

    internal EncryptionOptions ReadEncryption() => EncryptionEnvironmentReader.Read(this);

    internal HashingOptions ReadHashing() => HashingEnvironmentReader.Read(this);

    internal bool Has(string key) => data.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value);

    internal string Get(string key)
    {
        if (!data.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
            throw SettingsError.Missing(key);
        Display[key] = ConfigMasking.Mask(key, value);
        return value;
    }

    internal int Number(string key, int maximum) =>
        int.TryParse(Get(key), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
        && number > 0 && number <= maximum ? number : throw new InvalidDataException(key);

    internal string Choice(string key, params string[] choices)
    {
        var value = Get(key);
        return choices.Contains(value, StringComparer.Ordinal) ? value : throw new InvalidDataException(key);
    }

    internal bool Boolean(string key) =>
        bool.TryParse(Get(key), out var value) ? value : throw new InvalidDataException(key);

    internal Uri Endpoint(string key) =>
        Uri.TryCreate(Get(key), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
        && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
            ? uri : throw new InvalidDataException(key);

    internal string? OptionalString(string key) => Has(key) ? Get(key) : null;
    internal bool OptionalBool(string key, bool fallback) => Has(key) ? Boolean(key) : fallback;
    internal int? OptionalNumber(string key, int maximum) => Has(key) ? Number(key, maximum) : null;
    internal int? OptionalNonNegativeNumber(string key, int maximum) => Has(key) ? NonNegativeNumber(key, maximum) : null;

    internal int NonNegativeNumber(string key, int maximum) =>
        int.TryParse(Get(key), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
        && number >= 0 && number <= maximum ? number : throw new InvalidDataException(key);
    internal string[] OptionalList(string key) => Has(key)
        ? Get(key).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        : [];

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
