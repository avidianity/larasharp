using Larasharp.Framework.Support;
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

    internal LogOptions ReadLogging()
    {
        var stack = Get("LOG_STACK").Split(',', StringSplitOptions.TrimEntries);
        if (stack.Distinct(StringComparer.Ordinal).Count() != stack.Length || stack.Contains("stack", StringComparer.Ordinal)
            || stack.Any(name => !ValidChannel(name)))
            throw new InvalidDataException("LOG_STACK");
        var channel = Get("LOG_CHANNEL");
        if (!ValidChannel(channel))
            throw new InvalidDataException("LOG_CHANNEL");
        var minimum = Level("LOG_LEVEL");
        var levelKeys = IndexChannelLevelKeys();
        var levels = ApplicationOptions.Channels.Concat(stack).Concat(levelKeys.Keys).Append(channel).Append("slack").Append("stack")
            .Distinct(StringComparer.Ordinal).ToFrozenDictionary(
                name => name,
                name => ResolveChannelLevel(name, levelKeys, minimum),
                StringComparer.Ordinal);
        var slack = channel == "slack"
            || (channel == "stack" && stack.Contains("slack", StringComparer.Ordinal))
            || Has("LOG_SLACK_WEBHOOK_URL");
        return new(channel, Array.AsReadOnly(stack), Number("LOG_DAILY_DAYS", 36500), levels)
        {
            DefaultLevel = minimum,
            SlackWebhook = slack ? ReadWebhook() : null,
        };
    }

    internal BroadcastOptions ReadBroadcast() => BroadcastEnvironmentReader.Read(this);

    internal CookieDefaultsOptions ReadCookies(string environment) => CookieEnvironmentReader.Read(this, environment);

    internal EncryptionOptions ReadEncryption() => EncryptionEnvironmentReader.Read(this);

    internal HashingOptions ReadHashing() => HashingEnvironmentReader.Read(this);

    private static readonly string[] JwtDisplayKeys =
    [
        "JWT_ALGORITHM",
        "JWT_SECRET",
        "JWT_PREVIOUS_SECRETS",
        "JWT_PRIVATE_KEY",
        "JWT_PUBLIC_KEY",
        "JWT_KEY_ID",
        "JWT_ISSUER",
        "JWT_AUDIENCE",
        "JWT_TTL_MINUTES",
        "JWT_REFRESH_TTL_MINUTES",
        "JWT_LEEWAY_SECONDS",
        "JWT_COOKIE_NAME",
    ];

    internal AuthOptions ReadAuth()
    {
        foreach (var key in JwtDisplayKeys)
        {
            if (Has(key))
                _ = Get(key);
        }

        if (Has("AUTH_GUARD"))
        {
            var guard = Get("AUTH_GUARD");
            if (!ValidChannel(guard))
                throw new InvalidDataException("AUTH_GUARD");
            return new AuthOptions(guard);
        }

        return new AuthOptions(Has("JWT_SECRET") || Has("JWT_PRIVATE_KEY") || Has("JWT_PUBLIC_KEY") ? "jwt" : "null");
    }

    internal string NotificationTransport() => Has("NOTIFICATION_TRANSPORT")
        ? Get("NOTIFICATION_TRANSPORT") : OptionalString("MAIL_MAILER") == "array" ? "array" : "log";

    internal bool Has(string key) => data.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value);

    internal string Get(string key)
    {
        if (!data.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
            throw new InvalidDataException(key);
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

    internal Severity Level(string key, Severity? fallback = null)
    {
        if (fallback.HasValue && !Has(key))
            return fallback.Value;
        var value = Get(key);
        return Enum.TryParse<Severity>(value, true, out var level)
            && value.Equals(Enum.GetName(level), StringComparison.OrdinalIgnoreCase)
            ? level : throw new InvalidDataException(key);
    }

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

    private Dictionary<string, string> IndexChannelLevelKeys()
    {
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in data.Keys)
        {
            if (!key.StartsWith("LOG_", StringComparison.Ordinal) || !key.EndsWith("_LEVEL", StringComparison.Ordinal) || key.Length <= 10)
                continue;
            var channel = ToAsciiLower(key[4..^6]);
            if (!ValidChannel(channel))
                continue;
            if (!keys.TryAdd(channel, key))
                throw new InvalidDataException(key);
        }
        return keys;
    }

    private Severity ResolveChannelLevel(string name, Dictionary<string, string> levelKeys, Severity minimum)
    {
        var fallback = name == "stack" ? Severity.Debug : minimum;
        var key = levelKeys.TryGetValue(name, out var exact) ? exact : $"LOG_{name.ToUpperInvariant()}_LEVEL";
        return Level(key, fallback);
    }

    private Secret ReadWebhook()
    {
        const string key = "LOG_SLACK_WEBHOOK_URL";
        var uri = Endpoint(key);
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.Host is not ("hooks.slack.com" or "hooks.slack-gov.com")
            || !uri.AbsolutePath.StartsWith("/services/", StringComparison.Ordinal)
            || uri.Segments.Length != 5 || uri.AbsolutePath.EndsWith('/', StringComparison.Ordinal)
            || uri.Segments.Skip(1).Any(segment => segment.Trim('/').Length == 0))
            throw new InvalidDataException(key);
        return new Secret(uri.AbsoluteUri);
    }

    internal static bool ValidChannel(string name) => name.Length > 0 &&
        name.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');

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

    private static string ToAsciiLower(string value) =>
        string.Create(value.Length, value, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
                span[i] = char.IsAsciiLetterUpper(source[i]) ? (char)(source[i] + 32) : source[i];
        });
}
