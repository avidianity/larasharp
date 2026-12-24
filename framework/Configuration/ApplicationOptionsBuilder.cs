using Larasharp.Framework.Support;

namespace Larasharp.Framework.Configuration;

/// <summary>Mutable builder for customizing strongly-typed <see cref="ApplicationOptions"/> from application config files.</summary>
public sealed class ApplicationOptionsBuilder
{
    private readonly IReadOnlyDictionary<string, string> raw;
    private readonly Dictionary<string, object?> services;
    private readonly Dictionary<string, object?> custom;

    internal ApplicationOptionsBuilder(ApplicationOptions source)
    {
        raw = source.Raw;
        Vars = new Env(raw);
        App = source.App;
        Cookies = source.Cookies;
        Encryption = source.Encryption;
        Database = source.Database;
        Queue = source.Queue;
        Cache = source.Cache;
        Storage = source.Storage;
        Broadcast = source.Broadcast;
        Hashing = source.Hashing;
        Auth = source.Auth;
        Mail = source.Mail;
        NotificationTransport = source.NotificationTransport;
        Log = source.Log;
        RateLimits = source.RateLimits;
        Telemetry = source.Telemetry;
        RedisConnection = source.RedisConnection;
        AzureConnection = source.AzureConnection;
        AzureContainer = source.AzureContainer;
        FileOrigin = source.FileOrigin;
        FileKey = source.FileKey;
        services = new Dictionary<string, object?>(source.Services, StringComparer.OrdinalIgnoreCase);
        custom = new Dictionary<string, object?>(source.Custom, StringComparer.OrdinalIgnoreCase);
    }

    public Env Vars { get; }

    public AppOptions App { get; set; }
    public CookieDefaultsOptions Cookies { get; set; }
    public EncryptionOptions Encryption { get; set; }
    public DatabaseOptions Database { get; set; }
    public QueueOptions Queue { get; set; }
    public CacheOptions Cache { get; set; }
    public StorageOptions Storage { get; set; }
    public BroadcastOptions Broadcast { get; set; }
    public HashingOptions Hashing { get; set; }
    public AuthOptions Auth { get; set; }
    public MailOptions Mail { get; set; }
    public string NotificationTransport { get; set; }
    public LogOptions Log { get; set; }
    public RateLimitOptions RateLimits { get; set; }
    public TelemetryOptions Telemetry { get; set; }
    public Secret? RedisConnection { get; set; }
    public Secret? AzureConnection { get; set; }
    public string? AzureContainer { get; set; }
    public Uri FileOrigin { get; set; }
    public Secret FileKey { get; set; }

    internal IReadOnlyDictionary<string, object?> Services => services;
    internal IReadOnlyDictionary<string, object?> Custom => custom;

    /// <summary>Reads an environment variable from the process environment or loaded <c>.env</c> values.</summary>
    public string? Env(string key, string? defaultValue = null) => Vars.OptionalString(key) ?? defaultValue;

    /// <summary>Registers a nested configuration section flattened into dot-notation keys in <see cref="ConfigRepository"/>.</summary>
    public void Section(string name, ConfigMap values)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(values);
        var isServices = string.Equals(name, "services", StringComparison.OrdinalIgnoreCase);
        values.Flatten(name, (fullKey, value) =>
        {
            Set(fullKey, value);
            if (isServices)
                SetService(fullKey[(name.Length + 1)..], value);
        });
    }

    /// <summary>Sets or removes a dot-notation configuration entry exposed in <see cref="ConfigRepository"/>.</summary>
    public void Set(string key, object? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (value is null)
            custom.Remove(key);
        else
            custom[key] = value;
    }

    /// <summary>Registers a third-party service setting exposed under <c>services.&lt;key&gt;</c> in <see cref="ConfigRepository"/>.</summary>
    public void SetService(string key, object? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (value is null)
            services.Remove(key);
        else
            services[key] = value;
    }
}
