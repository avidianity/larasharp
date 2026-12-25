using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;
using System.Globalization;

namespace Larasharp.Framework.Tenancy;

/// <summary>Reads <c>TENANCY_*</c> environment variables into <see cref="TenancyOptions"/>.</summary>
internal static class TenancyOptionsLoader
{
    internal static TenancyOptions Load(ApplicationOptions? application)
    {
        var options = new TenancyOptions();
        if (application is null)
            return options;
        LoadDatabase(application, options);
        LoadHosts(application, options);
        LoadHttp(application, options);
        options.PauseRetryAfter = ReadSeconds(application, "TENANCY_PAUSE_RETRY_AFTER_SECONDS") ?? options.PauseRetryAfter;
        options.ScheduleParallelism = ReadInt(application, "TENANCY_SCHEDULE_PARALLELISM") ?? options.ScheduleParallelism;
        return options;
    }

    private static void LoadDatabase(ApplicationOptions application, TenancyOptions options)
    {
        options.DatabasePrefix = Read(application, "TENANCY_DB_PREFIX") ?? options.DatabasePrefix;
        options.DatabaseMaxPoolSize = ReadInt(application, "TENANCY_DB_MAX_POOL_SIZE") ?? options.DatabaseMaxPoolSize;
        options.DatabaseIdleTimeout = ReadSeconds(application, "TENANCY_DB_IDLE_SECONDS") ?? options.DatabaseIdleTimeout;
        options.DatabaseHost = Read(application, "TENANCY_DB_HOST") ?? options.DatabaseHost;
        options.DatabasePort = ReadInt(application, "TENANCY_DB_PORT") ?? options.DatabasePort;
        options.DatabaseUsername = Read(application, "TENANCY_DB_USERNAME") ?? options.DatabaseUsername;
        if (Read(application, "TENANCY_DB_PASSWORD") is { } dbPass)
            options.DatabasePassword = new Secret(dbPass);
        options.SqliteDirectory = Read(application, "TENANCY_SQLITE_DIR") ?? options.SqliteDirectory;
    }

    private static void LoadHttp(ApplicationOptions application, TenancyOptions options)
    {
        options.Header = Read(application, "TENANCY_HEADER") ?? options.Header;
        options.CacheLifetime = ReadSeconds(application, "TENANCY_CACHE_SECONDS") ?? options.CacheLifetime;
        options.MaxCacheEntries = ReadInt(application, "TENANCY_CACHE_MAX_ENTRIES") ?? options.MaxCacheEntries;
    }

    private static void LoadHosts(ApplicationOptions application, TenancyOptions options)
    {
        options.CentralHosts = ReadList(application, "TENANCY_CENTRAL_HOSTS") ?? options.CentralHosts;
        options.SharedHosts = ReadList(application, "TENANCY_SHARED_HOSTS") ?? options.SharedHosts;
    }

    private static string? Read(ApplicationOptions application, string name) =>
        application.Raw.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    private static string[]? ReadList(ApplicationOptions application, string name) =>
        Read(application, name)?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static TimeSpan? ReadSeconds(ApplicationOptions application, string name) =>
        ReadInt(application, name) is { } seconds ? TimeSpan.FromSeconds(seconds) : null;

    private static int? ReadInt(ApplicationOptions application, string name)
    {
        if (Read(application, name) is not { } raw)
            return null;
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : throw new InvalidDataException(name);
    }
}
