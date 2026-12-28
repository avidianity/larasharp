using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Framework.Tenancy.Databases;

namespace Larasharp.Framework.Tenancy;

/// <summary>Settings of the tenancy package. The provider fills them from the <c>TENANCY_*</c> variables first.</summary>
public sealed record TenancyOptions : ISettingsResolver<TenancyOptions>
{
    public static string Section => "tenancy";

    TenancyOptions ISettingsResolver<TenancyOptions>.Resolve(IServiceProvider services) =>
        TenancyServiceProvider.ResolveOptions(this);

    public static TenancyOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        if (env.OptionalString("TENANCY_SQLITE_DIR") is not null)
            throw SettingsError.Of("TENANCY_SQLITE_DIR", "is now DB_SQLITE_DIR.");
        var defaults = new TenancyOptions();
        return defaults with
        {
            DatabasePrefix = env.String("TENANCY_DB_PREFIX", defaults.DatabasePrefix),
            DatabaseMaxPoolSize = Number(env, "TENANCY_DB_MAX_POOL_SIZE") ?? defaults.DatabaseMaxPoolSize,
            DatabaseIdleTimeout = Seconds(env, "TENANCY_DB_IDLE_SECONDS", defaults.DatabaseIdleTimeout),
            DatabaseHost = env.OptionalString("TENANCY_DB_HOST"),
            DatabasePort = Number(env, "TENANCY_DB_PORT"),
            DatabaseUsername = env.OptionalString("TENANCY_DB_USERNAME"),
            DatabasePassword = env.OptionalSecret("TENANCY_DB_PASSWORD"),
            CentralHosts = env.List("TENANCY_CENTRAL_HOSTS"),
            SharedHosts = env.List("TENANCY_SHARED_HOSTS"),
            Header = env.OptionalString("TENANCY_HEADER"),
            CacheLifetime = Seconds(env, "TENANCY_CACHE_SECONDS", defaults.CacheLifetime),
            MaxCacheEntries = Number(env, "TENANCY_CACHE_MAX_ENTRIES") ?? defaults.MaxCacheEntries,
            PauseRetryAfter = Seconds(env, "TENANCY_PAUSE_RETRY_AFTER_SECONDS", defaults.PauseRetryAfter),
            ScheduleParallelism = Number(env, "TENANCY_SCHEDULE_PARALLELISM") ?? defaults.ScheduleParallelism,
        };
    }

    public void Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _ = (services.GetService<TenancyOptions>() ?? this).Validated();
    }

    private static TimeSpan Seconds(Env env, string name, TimeSpan fallback) =>
        Number(env, name) is { } seconds ? TimeSpan.FromSeconds(seconds) : fallback;

    private static int? Number(Env env, string name)
    {
        try
        {
            return env.OptionalInt(name);
        }
        catch (InvalidDataException error)
        {
            throw SettingsError.Invalid(name, error);
        }
    }

    /// <summary>Gets or sets the text before the tenant code in the name of a new tenant database.</summary>
    public string DatabasePrefix { get; set; } = "tenant_";

    /// <summary>Gets or sets the most connections that one server opens to one tenant database.</summary>
    public int DatabaseMaxPoolSize { get; set; } = 10;

    /// <summary>Gets or sets how long the connection pool of an unused tenant stays open.</summary>
    public TimeSpan DatabaseIdleTimeout { get; set; } = TimeSpan.FromSeconds(300);

    /// <summary>Gets or sets the host of tenant databases. The central host is the default.</summary>
    public string? DatabaseHost { get; set; }

    /// <summary>Gets or sets the port of tenant databases. The central port is the default.</summary>
    public int? DatabasePort { get; set; }

    /// <summary>Gets or sets the user of tenant databases. The central user is the default.</summary>
    public string? DatabaseUsername { get; set; }

    /// <summary>Gets or sets the password of tenant databases. The central password is the default.</summary>
    public Secret? DatabasePassword { get; set; }

    /// <summary>Gets or sets the request header that holds a tenant code. Off by default.</summary>
    /// <remarks>
    /// On a shared host any client may send it, because it only selects a tenant, like a hostname does.
    /// Without shared hosts only a trusted proxy may set it, and must remove it from outside requests.
    /// </remarks>
    public string? Header { get; set; }

    /// <summary>Gets or sets how long one server remembers a tenant lookup, also for unknown hostnames.</summary>
    public TimeSpan CacheLifetime { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Gets or sets the most lookups that one server remembers.</summary>
    public int MaxCacheEntries { get; set; } = 10_000;

    /// <summary>Gets or sets the hostnames that serve central routes.</summary>
    public IReadOnlyList<string> CentralHosts { get; set; } = [];

    /// <summary>Gets or sets the hostnames that serve all tenants, such as <c>api.example.com</c>. Off by default.</summary>
    public IReadOnlyList<string> SharedHosts { get; set; } = [];

    /// <summary>Gets or sets the <c>Retry-After</c> value of responses for a paused tenant.</summary>
    public TimeSpan PauseRetryAfter { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Gets or sets in how many tenants one scheduler works at the same time.</summary>
    public int ScheduleParallelism { get; set; } = 4;

    internal IReadOnlySet<string> NormalizedCentralHosts { get; private set; } = new HashSet<string>(StringComparer.Ordinal);

    internal IReadOnlySet<string> NormalizedSharedHosts { get; private set; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Gets the host of new links, or null when the application has no shared host.</summary>
    internal string? FirstSharedHost { get; private set; }

    internal bool IsCentralHost(string? host) => Contains(NormalizedCentralHosts, host);

    internal bool IsSharedHost(string? host) => Contains(NormalizedSharedHosts, host);

    /// <summary>Returns the normalized form of a shared host, or null for every other host.</summary>
    internal string? FindSharedHost(string? host) => IsSharedHost(host) ? TenantHostname.TryNormalize(host) : null;

    /// <summary>Returns whether a host serves central routes or all tenants, so no tenant can own it.</summary>
    internal bool IsReservedHost(string? host) => IsCentralHost(host) || IsSharedHost(host);

    internal TenancyOptions Validated()
    {
        ValidateDatabase();
        ValidateHttp();
        Require(ScheduleParallelism >= 1, "TENANCY_SCHEDULE_PARALLELISM must be at least 1.");
        NormalizedCentralHosts = Normalize(CentralHosts, "TENANCY_CENTRAL_HOSTS");
        NormalizedSharedHosts = Normalize(SharedHosts, "TENANCY_SHARED_HOSTS");
        FirstSharedHost = SharedHosts is [var first, ..] ? FindSharedHost(first) : null;
        var both = NormalizedSharedHosts.FirstOrDefault(NormalizedCentralHosts.Contains);
        Require(both is null, $"'{both}' is in TENANCY_CENTRAL_HOSTS and in TENANCY_SHARED_HOSTS. A host serves either central routes or tenants.");
        return this;
    }

    private void ValidateDatabase()
    {
        TenantDatabaseName.ValidatePrefix(DatabasePrefix);
        Require(DatabaseMaxPoolSize >= 1, "TENANCY_DB_MAX_POOL_SIZE must be at least 1.");
        Require(DatabaseIdleTimeout > TimeSpan.Zero, "TENANCY_DB_IDLE_SECONDS must be positive.");
        Require(DatabasePort is null or (>= 1 and <= 65535), "TENANCY_DB_PORT must be between 1 and 65535.");
    }

    private void ValidateHttp()
    {
        Require(CacheLifetime >= TimeSpan.Zero, "TENANCY_CACHE_SECONDS must not be negative.");
        Require(MaxCacheEntries >= 1, "TENANCY_CACHE_MAX_ENTRIES must be at least 1.");
        Require(PauseRetryAfter > TimeSpan.Zero, "TENANCY_PAUSE_RETRY_AFTER_SECONDS must be positive.");
        Require(Header is null || IsValidHeaderName(Header), "TENANCY_HEADER must be a header name of letters, digits, dashes, and underscores.");
    }

    private static HashSet<string> Normalize(IReadOnlyList<string> hosts, string variable)
    {
        var normalized = new HashSet<string>(StringComparer.Ordinal);
        foreach (var host in hosts)
            normalized.Add(TenantHostname.TryNormalize(host) ?? throw new InvalidOperationException($"{variable} contains '{host}', which is not a hostname."));
        return normalized;
    }

    private static bool Contains(IReadOnlySet<string> hosts, string? host) =>
        hosts.Count > 0 && TenantHostname.TryNormalize(host) is { } hostname && hosts.Contains(hostname);

    private static bool IsValidHeaderName(string header) =>
        header.Length > 0 && header.All(static character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
