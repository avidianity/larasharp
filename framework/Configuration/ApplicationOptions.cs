using Larasharp.Framework.Support;
using System.Collections.Frozen;
using System.Security.Cryptography;
using dotenv.net;

namespace Larasharp.Framework.Configuration;

public sealed class ApplicationOptions
{
    internal static readonly string[] Channels = ["daily", "single", "stderr", "stdout", "otel", "opentelemetry", "null"];

    private ApplicationOptions(EnvironmentValues values, string fileName)
    {
        FileName = fileName;
        App = values.ReadApp();
        Encryption = values.ReadEncryption();
        Database = values.ReadDatabase();
        DatabaseConfigured = Database.Password.Reveal() is not ("" or "change-me");
        Queue = new(values.Get("QUEUE_CONNECTION"));
        Cache = new(values.Get("CACHE_STORE"));
        Storage = new(values.Get("FILESYSTEM_DISK"));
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
        FileKey = ReadFileKey(values, App.Environment);
        Mail = values.ReadMail();
        NotificationTransport = values.NotificationTransport(Mail.Mailer);
        RateLimits = new(values.Number("RATE_LIMIT_PER_MINUTE", int.MaxValue));
        Telemetry = new(values.Boolean("OTEL_ENABLED"), values.Endpoint("OTEL_EXPORTER_OTLP_ENDPOINT"));
        Log = values.ReadLogging();
        Raw = values.Raw;
        Display = values.Display.ToFrozenDictionary(StringComparer.Ordinal);
        Services = FrozenDictionary<string, object?>.Empty;
    }

    private ApplicationOptions(ApplicationOptions source, ApplicationOptionsBuilder builder)
    {
        FileName = source.FileName;
        App = builder.App;
        Encryption = builder.Encryption;
        Database = builder.Database;
        DatabaseConfigured = Database.Password.Reveal() is not ("" or "change-me");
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
        Mail = builder.Mail;
        NotificationTransport = builder.NotificationTransport;
        RateLimits = builder.RateLimits;
        Telemetry = builder.Telemetry;
        Log = builder.Log;
        Raw = source.Raw;
        Display = source.Display;
        Services = builder.Services.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private void ValidateDatabase()
    {
        if (!DatabaseConfigured && (App.Environment == "production" || Cache.Store == "database" || Queue.Connection == "database"))
            throw new InvalidDataException("DB_PASSWORD");
    }

    private static Secret ReadFileKey(EnvironmentValues values, string environment)
    {
        var key = values.Get("FILESYSTEM_KEY");
        if (key == "change-me" && environment is "local" or "testing")
            key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        if (key.Length != 64 || !key.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("FILESYSTEM_KEY");
        return new(key);
    }

    public string FileName { get; }
    public bool DatabaseConfigured { get; }
    public Secret? RedisConnection { get; }
    public Secret? AzureConnection { get; }
    public string? AzureContainer { get; }
    public Uri FileOrigin { get; }
    public Secret FileKey { get; }
    public AppOptions App { get; }
    public EncryptionOptions Encryption { get; }
    public DatabaseOptions Database { get; }
    public QueueOptions Queue { get; }
    public CacheOptions Cache { get; }
    public StorageOptions Storage { get; }
    public BroadcastOptions Broadcast { get; }
    public HashingOptions Hashing { get; }
    public AuthOptions Auth { get; }
    public MailOptions Mail { get; }
    public string NotificationTransport { get; }
    public LogOptions Log { get; }
    public RateLimitOptions RateLimits { get; }
    public TelemetryOptions Telemetry { get; }
    public FrozenDictionary<string, string> Display { get; }
    public FrozenDictionary<string, object?> Services { get; }
    internal IReadOnlyDictionary<string, string> Raw { get; }

    /// <summary>Returns a new <see cref="ApplicationOptions"/> with code-level configuration overrides applied.</summary>
    public ApplicationOptions Configure(Action<ApplicationOptionsBuilder>? configure)
    {
        if (configure is null)
            return this;
        var builder = new ApplicationOptionsBuilder(this);
        configure(builder);
        return new ApplicationOptions(this, builder);
    }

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
        return new(new EnvironmentValues(data), Path.GetFileName(path));
    }
}
