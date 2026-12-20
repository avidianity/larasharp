using Larasharp.Framework.Config;
using Larasharp.Framework.Support;
using System.Collections.Frozen;
using System.Globalization;
using System.Security.Cryptography;
using dotenv.net;

namespace Larasharp.Framework.Configuration;

public sealed class ApplicationOptions
{
    private static readonly string[] Channels = ["daily", "single", "stderr", "otel", "null"];

    private ApplicationOptions(Values values)
    {
        App = new(values.Get("APP_NAME"), values.Choice("APP_ENV", "local", "testing", "staging", "production"));
        Database = values.ReadDatabase();
        DatabaseConfigured = Database.Password.Reveal() is not ("" or "change-me");
        Queue = new(values.Get("QUEUE_CONNECTION"));
        Cache = new(values.Get("CACHE_STORE"));
        Storage = new(values.Get("FILESYSTEM_DISK"));
        ValidateDatabase();
        if (Cache.Store == "redis" || Queue.Connection == "redis" || values.Has("REDIS_CONNECTION"))
            RedisConnection = new(values.Get("REDIS_CONNECTION"));
        if (Storage.Disk == "azure" || values.Has("AZURE_STORAGE_CONNECTION"))
        {
            AzureConnection = new(values.Get("AZURE_STORAGE_CONNECTION"));
            AzureContainer = values.Get("AZURE_STORAGE_CONTAINER");
        }
        FileOrigin = values.Endpoint("FILESYSTEM_URL");
        if (FileOrigin.Scheme != Uri.UriSchemeHttps || !FileOrigin.AbsolutePath.EndsWith('/', StringComparison.Ordinal))
            throw new InvalidDataException("FILESYSTEM_URL");
        FileKey = ReadFileKey(values, App.Environment);
        Mail = new(values.Get("MAIL_MAILER"));
        NotificationTransport = values.NotificationTransport(Mail.Mailer);
        RateLimits = new(values.Number("RATE_LIMIT_PER_MINUTE", int.MaxValue));
        Telemetry = new(values.Boolean("OTEL_ENABLED"), values.Endpoint("OTEL_EXPORTER_OTLP_ENDPOINT"));
        Log = ReadLogging(values);
        Display = values.Display.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private void ValidateDatabase()
    {
        if (!DatabaseConfigured && (App.Environment == "production" || Cache.Store == "database" || Queue.Connection == "database"))
            throw new InvalidDataException("DB_PASSWORD");
    }

    private static Secret ReadFileKey(Values values, string environment)
    {
        var key = values.Get("FILESYSTEM_KEY");
        if (key == "change-me" && environment is "local" or "testing")
            key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        if (key.Length != 64 || !key.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("FILESYSTEM_KEY");
        return new(key);
    }

    public bool DatabaseConfigured { get; }
    public Secret? RedisConnection { get; }
    public Secret? AzureConnection { get; }
    public string? AzureContainer { get; }
    public Uri FileOrigin { get; }
    public Secret FileKey { get; }
    public AppOptions App { get; }
    public DatabaseOptions Database { get; }
    public QueueOptions Queue { get; }
    public CacheOptions Cache { get; }
    public StorageOptions Storage { get; }
    public MailOptions Mail { get; }
    public string NotificationTransport { get; }
    public LogOptions Log { get; }
    public RateLimitOptions RateLimits { get; }
    public TelemetryOptions Telemetry { get; }
    public FrozenDictionary<string, string> Display { get; }

    public static ApplicationOptions Load(string path)
    {
        FileProtection.Check(path);
        return Read(path);
    }

    public static ApplicationOptions LoadLocalDefaults(string root)
    {
        var options = Read(Path.Combine(root, ".env.example"));
        if (options.App.Environment != "local" || options.DatabaseConfigured)
            throw new InvalidDataException("APP_ENV");
        return options;
    }

    private static ApplicationOptions Read(string path)
    {
        var data = DotEnv.Read(new DotEnvOptions(ignoreExceptions: false, envFilePaths: [path],
            trimValues: true, overwriteExistingVars: true, supportVariableExpansion: false));
        return new(new Values(data));
    }

    private static LogOptions ReadLogging(Values values)
    {
        var stack = values.Get("LOG_STACK").Split(',', StringSplitOptions.TrimEntries);
        if (stack.Except(Channels, StringComparer.Ordinal).Any())
            throw new InvalidDataException("LOG_STACK");
        var minimum = values.Level("LOG_LEVEL");
        var levels = Channels.Append("stack").ToFrozenDictionary(name => name,
            name => values.Level($"LOG_{name.ToUpperInvariant()}_LEVEL", minimum), StringComparer.Ordinal);
        return new(values.Choice("LOG_CHANNEL", [.. Channels, "stack"]), Array.AsReadOnly(stack),
            values.Number("LOG_DAILY_DAYS", 36500), levels);
    }

    private sealed class Values(IDictionary<string, string> data)
    {
        internal Dictionary<string, string> Display { get; } = new(StringComparer.Ordinal);

        internal DatabaseOptions ReadDatabase()
        {
            if (!data.Keys.Any(key => key.StartsWith("DB_", StringComparison.Ordinal)))
                return new("", 5432, "", "", new Secret(""));
            return new(Get("DB_HOST"), Number("DB_PORT", 65535), Get("DB_DATABASE"), Get("DB_USERNAME"),
                new Secret(data.TryGetValue("DB_PASSWORD", out var password) && !string.IsNullOrWhiteSpace(password)
                    ? Get("DB_PASSWORD") : ""));
        }

        internal string NotificationTransport(string mailer) => Has("NOTIFICATION_TRANSPORT")
            ? Get("NOTIFICATION_TRANSPORT") : mailer == "array" ? "array" : "log";

        internal bool Has(string key) => data.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value);

        internal string Get(string key)
        {
            if (!data.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
                throw new InvalidDataException(key);
            Display[key] = key is "DB_PASSWORD" or "REDIS_CONNECTION" or "AZURE_STORAGE_CONNECTION" or "FILESYSTEM_KEY" ? "***" : value;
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
            if (fallback.HasValue && !data.ContainsKey(key))
                return fallback.Value;
            var value = Get(key);
            return Enum.TryParse<Severity>(value, true, out var level)
                && value.Equals(Enum.GetName(level), StringComparison.OrdinalIgnoreCase)
                ? level : throw new InvalidDataException(key);
        }
    }
}
