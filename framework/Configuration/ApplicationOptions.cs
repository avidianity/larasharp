using Larasharp.Framework.Support;
using System.Collections.Frozen;
using System.Security.Cryptography;
using dotenv.net;

namespace Larasharp.Framework.Configuration;

public sealed class ApplicationOptions
{
    internal static readonly string[] Channels = ["daily", "single", "stderr", "stdout", "otel", "opentelemetry", "null"];
    private readonly FrozenDictionary<string, string> display;

    private ApplicationOptions(EnvironmentValues values, string fileName, string? basePath = null)
    {
        FileName = fileName;
        App = values.ReadApp();
        Cookies = values.ReadCookies(App.Environment);
        Encryption = values.ReadEncryption();
        Database = values.ReadDatabase(basePath);
        DatabaseConfigured = IsDatabaseConfigured(Database);
        Queue = new(values.Get("QUEUE_CONNECTION"));
        Cache = new(values.Get("CACHE_STORE"));
        Storage = new(values.Get("FILESYSTEM_DISK"))
        {
            Shared = values.OptionalBool("FILESYSTEM_SHARED", fallback: false),
        };
        Broadcast = values.ReadBroadcast();
        Hashing = values.ReadHashing();
        Auth = values.ReadAuth();
        ValidateDatabase();
        if (Cache.Store == "redis" || Queue.Connection == "redis" || Broadcast.Default == "redis" || values.Has("REDIS_CONNECTION"))
            RedisConnection = new(values.Get("REDIS_CONNECTION"));
        if (Storage.Disk == "azure" || values.Has("AZURE_STORAGE_CONNECTION"))
        {
            AzureConnection = new(values.Get("AZURE_STORAGE_CONNECTION"));
            AzureContainer = values.Get("AZURE_STORAGE_CONTAINER");
        }
        FileOrigin = values.Endpoint("FILESYSTEM_URL");
        if (FileOrigin.Scheme != Uri.UriSchemeHttps || !FileOrigin.AbsolutePath.EndsWith('/', StringComparison.Ordinal))
            throw new InvalidDataException("FILESYSTEM_URL");
        (FileKey, FileKeyGenerated) = ReadFileKey(values, App.Environment);
        NotificationTransport = values.NotificationTransport();
        RateLimits = new(values.Number("RATE_LIMIT_PER_MINUTE", int.MaxValue));
        Telemetry = new(values.Boolean("OTEL_ENABLED"), values.Endpoint("OTEL_EXPORTER_OTLP_ENDPOINT"));
        Log = values.ReadLogging();
        Raw = values.Raw;
        display = values.Display.ToFrozenDictionary(StringComparer.Ordinal);
        Vars = new Env(Raw);
        Settings = new SettingsStore(Raw);
        Services = FrozenDictionary<string, object?>.Empty;
        Custom = FrozenDictionary<string, object?>.Empty;
    }

    private ApplicationOptions(ApplicationOptions source, ApplicationOptionsBuilder builder)
    {
        FileName = source.FileName;
        App = builder.App with { Instance = source.App.Instance };
        Cookies = builder.Cookies;
        Encryption = builder.Encryption;
        Database = builder.Database;
        DatabaseConfigured = IsDatabaseConfigured(Database);
        Queue = builder.Queue;
        Cache = builder.Cache;
        Storage = builder.Storage;
        Broadcast = builder.Broadcast;
        Hashing = builder.Hashing;
        Auth = builder.Auth;
        ValidateDatabase();
        RedisConnection = builder.RedisConnection;
        AzureConnection = builder.AzureConnection;
        AzureContainer = builder.AzureContainer;
        FileOrigin = builder.FileOrigin;
        if (FileOrigin.Scheme != Uri.UriSchemeHttps || !FileOrigin.AbsolutePath.EndsWith('/', StringComparison.Ordinal))
            throw new InvalidDataException("FILESYSTEM_URL");
        FileKey = builder.FileKey;
        FileKeyGenerated = source.FileKeyGenerated && ReferenceEquals(builder.FileKey, source.FileKey);
        NotificationTransport = builder.NotificationTransport;
        RateLimits = builder.RateLimits;
        Telemetry = builder.Telemetry;
        Log = builder.Log;
        Raw = source.Raw;
        display = source.display;
        Vars = builder.Vars;
        Settings = builder.Settings;
        Services = builder.Services.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        Custom = builder.Custom.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Only the driver of a third party knows which settings it needs, so choosing it is enough.</summary>
    private static bool IsDatabaseConfigured(DatabaseOptions database) => database.Driver switch
    {
        "sqlite" => !string.IsNullOrWhiteSpace(database.Database),
        DatabaseEnvironmentReader.DefaultDriver => database.Password.Reveal() is not ("" or "change-me"),
        _ => true,
    };

    private void ValidateDatabase()
    {
        var isSqlite = string.Equals(Database.Driver, "sqlite", StringComparison.Ordinal);
        if (!DatabaseConfigured && (App.Environment == "production" || Cache.Store == "database" || Queue.Connection == "database"))
        {
            var setting = isSqlite ? "DB_DATABASE" : "DB_PASSWORD";
            throw isSqlite || Database.Password.IsEmpty ? SettingsError.Missing(setting) : SettingsError.Example(setting);
        }

        if (isSqlite)
            ValidateSqlite();
    }

    private void ValidateSqlite()
    {
        if (Database.ReadHosts.Count > 0)
            throw SafeConfigError("DB_READ_HOSTS is not supported by the sqlite database driver.");
        if (!string.IsNullOrWhiteSpace(Database.SslMode))
            throw SafeConfigError("DB_SSLMODE is not supported by the sqlite database driver.");
        if (Cache.Store == "database")
            throw SafeConfigError("CACHE_STORE=database requires PostgreSQL (DB_CONNECTION=pgsql) and is not supported with DB_CONNECTION=sqlite. Use CACHE_STORE=array, redis, or null instead.");
        if (Queue.Connection == "database")
            throw SafeConfigError("QUEUE_CONNECTION=database requires PostgreSQL (DB_CONNECTION=pgsql) and is not supported with DB_CONNECTION=sqlite. Use QUEUE_CONNECTION=sync, redis, or null instead.");
    }

    /// <summary>A value stays masked when at least one reader treated it as a secret.</summary>
    private FrozenDictionary<string, string> MergeDisplay()
    {
        var merged = new Dictionary<string, string>(display, StringComparer.Ordinal);
        foreach (var (key, value) in Settings.DisplayAll().Append(Vars.Display).SelectMany(static read => read))
        {
            if (merged.GetValueOrDefault(key) != ConfigMasking.Hidden)
                merged[key] = value;
        }
        return merged.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static InvalidDataException SafeConfigError(string message)
    {
        var error = new InvalidDataException(message);
        error.Data["larasharp.config.safe"] = true;
        return error;
    }

    private static (Secret Key, bool Generated) ReadFileKey(EnvironmentValues values, string environment)
    {
        var key = values.Get("FILESYSTEM_KEY");
        var generated = false;
        if (key == "change-me" && environment is "local" or "testing")
        {
            key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            generated = true;
        }
        if (key.Length != 64 || !key.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("FILESYSTEM_KEY");
        return (new(key), generated);
    }

    public string FileName { get; }
    public bool DatabaseConfigured { get; }
    public Secret? RedisConnection { get; }
    public Secret? AzureConnection { get; }
    public string? AzureContainer { get; }
    public Uri FileOrigin { get; }
    public Secret FileKey { get; }
    public bool FileKeyGenerated { get; }
    public AppOptions App { get; }
    public CookieDefaultsOptions Cookies { get; }
    public EncryptionOptions Encryption { get; }
    public DatabaseOptions Database { get; }
    public QueueOptions Queue { get; }
    public CacheOptions Cache { get; }
    public StorageOptions Storage { get; }
    public BroadcastOptions Broadcast { get; }
    public HashingOptions Hashing { get; }
    public AuthOptions Auth { get; }
    public string NotificationTransport { get; }
    public LogOptions Log { get; }
    public RateLimitOptions RateLimits { get; }
    public TelemetryOptions Telemetry { get; }

    /// <summary>The settings that packages own.</summary>
    public SettingsStore Settings { get; }

    /// <summary>The settings that were read so far, with masked secrets.</summary>
    public FrozenDictionary<string, string> Display => MergeDisplay();
    public FrozenDictionary<string, object?> Services { get; }
    public FrozenDictionary<string, object?> Custom { get; }
    internal IReadOnlyDictionary<string, string> Raw { get; }
    internal Env Vars { get; }

    /// <summary>Returns a new <see cref="ApplicationOptions"/> with code-level configuration overrides applied.</summary>
    public ApplicationOptions Configure(Action<ApplicationOptionsBuilder>? configure)
    {
        if (configure is null)
            return this;
        var builder = new ApplicationOptionsBuilder(this);
        configure(builder);
        return new ApplicationOptions(this, builder);
    }

    public static ApplicationOptions Load(string path) => Load(path, overrides: null);

    public static ApplicationOptions Load(string path, IReadOnlyDictionary<string, string>? overrides)
    {
        FileProtection.Check(path);
        return Read(path, overrides);
    }

    public static ApplicationOptions FromEnvironment(IReadOnlyDictionary<string, string>? variables = null, string sourceName = "environment") =>
        FromEnvironment(variables, sourceName, basePath: null);

    internal static ApplicationOptions FromEnvironment(
        IReadOnlyDictionary<string, string>? variables,
        string sourceName,
        string? basePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);
        var data = variables is null
            ? ReadProcessEnvironment()
            : CopyOverrides(variables);
        return new(new EnvironmentValues(data), sourceName, basePath);
    }

    public static ApplicationOptions LoadLocalDefaults(string root)
    {
        var options = Read(SamplePath(root), overrides: null);
        if (options.App.Environment != "local" || options.DatabaseConfigured)
            throw new InvalidDataException("APP_ENV");
        return options;
    }

    /// <summary>Only the sample itself must be harmless. The values of the process environment are real.</summary>
    internal static ApplicationOptions LoadLocalDefaults(string root, IReadOnlyDictionary<string, string> overrides)
    {
        _ = LoadLocalDefaults(root);
        return Read(SamplePath(root), overrides);
    }

    internal static string SamplePath(string root) => Path.Combine(root, ".env.example");

    internal static Dictionary<string, string> ReadProcessEnvironment()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is not string key || entry.Value is not string raw)
                continue;
            var trimmed = raw.Trim();
            if (trimmed.Length > 0)
                result[key] = trimmed;
        }
        return result;
    }

    internal static IDictionary<string, string> ReadFileRaw(string path)
    {
        try
        {
            return DotEnv.Read(new DotEnvOptions(ignoreExceptions: false, envFilePaths: [path],
                trimValues: true, overwriteExistingVars: true, supportVariableExpansion: false));
        }
        catch (FileNotFoundException error) when (error.FileName is null)
        {
            throw new FileNotFoundException(error.Message, path, error);
        }
    }

    private static ApplicationOptions Read(string path, IReadOnlyDictionary<string, string>? overrides)
    {
        var data = new Dictionary<string, string>(ReadFileRaw(path), StringComparer.Ordinal);
        if (overrides is not null)
        {
            foreach (var (key, value) in overrides)
            {
                var trimmed = value?.Trim();
                if (!string.IsNullOrEmpty(trimmed))
                    data[key] = trimmed;
            }
        }
        return new(new EnvironmentValues(data), Path.GetFileName(path), Path.GetDirectoryName(Path.GetFullPath(path)));
    }

    private static Dictionary<string, string> CopyOverrides(IReadOnlyDictionary<string, string> variables)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in variables)
        {
            var trimmed = value?.Trim();
            if (!string.IsNullOrEmpty(trimmed))
                result[key] = trimmed;
        }
        return result;
    }
}
