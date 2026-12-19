using System.Collections.Frozen;
using System.Globalization;
using System.Security.Cryptography;
using dotenv.net;

namespace Larasharp.Platform.Core;

public sealed record AppOptions(string Name, string Environment);
public sealed record DatabaseOptions(string Host, int Port, string Database, string Username, Secret Password);
public sealed record QueueOptions(string Connection);
public sealed record CacheOptions(string Store);
public sealed record StorageOptions(string Disk);
public sealed record MailOptions(string Mailer);
public sealed record RateLimitOptions(int PerMinute);
public sealed record TelemetryOptions(bool Enabled, Uri Endpoint);
public sealed record LogOptions(string Channel, IReadOnlyList<string> Stack, int DailyDays,
    FrozenDictionary<string, Severity> Levels);

public sealed class ApplicationOptions
{
    private static readonly string[] Channels = ["daily", "single", "stderr", "otel", "null"];

    private ApplicationOptions(Values values)
    {
        App = new(values.Get("APP_NAME"), values.Choice("APP_ENV", "local", "testing", "staging", "production"));
        Database = values.ReadDatabase();
        DatabaseConfigured = Database.Password.Reveal() is not ("" or "change-me");
        Queue = new(values.Choice("QUEUE_CONNECTION", "database", "sync", "array", "redis"));
        Cache = new(values.Choice("CACHE_STORE", "array", "database", "redis", "null"));
        Storage = new(values.Choice("FILESYSTEM_DISK", "local", "array", "azure"));
        ValidateDatabase();
        if (Cache.Store == "redis" || Queue.Connection == "redis")
            RedisConnection = new(values.Get("REDIS_CONNECTION"));
        if (Storage.Disk == "azure")
        {
            AzureConnection = new(values.Get("AZURE_STORAGE_CONNECTION"));
            AzureContainer = values.Get("AZURE_STORAGE_CONTAINER");
        }
        FileOrigin = values.Endpoint("FILESYSTEM_URL");
        if (FileOrigin.Scheme != Uri.UriSchemeHttps || FileOrigin.AbsolutePath != "/files/")
            throw new InvalidDataException("FILESYSTEM_URL");
        FileKey = ReadFileKey(values, App.Environment);
        Mail = new(values.Choice("MAIL_MAILER", "log", "array"));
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
                && level.ToString().Equals(value, StringComparison.OrdinalIgnoreCase)
                ? level : throw new InvalidDataException(key);
        }
    }
}
