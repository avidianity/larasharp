using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;
using System.Globalization;

namespace Larasharp.Framework.Tenancy;

/// <summary>Reads <c>TENANCY_*</c> environment variables into <see cref="TenancyOptions"/>.</summary>
internal static class TenancyOptionsLoader
{
    internal static TenancyOptions Load(ApplicationOptions? application) =>
        application is null ? new TenancyOptions() : From(application.Raw);

    /// <summary>Reads the settings of a program that is not the application, such as a router in front of it.</summary>
    internal static TenancyOptions From(IReadOnlyDictionary<string, string> values)
    {
        var options = new TenancyOptions();
        LoadDatabase(values, options);
        LoadHosts(values, options);
        LoadHttp(values, options);
        options.PauseRetryAfter = ReadSeconds(values, "TENANCY_PAUSE_RETRY_AFTER_SECONDS") ?? options.PauseRetryAfter;
        options.ScheduleParallelism = ReadInt(values, "TENANCY_SCHEDULE_PARALLELISM") ?? options.ScheduleParallelism;
        return options;
    }

    private static void LoadDatabase(IReadOnlyDictionary<string, string> values, TenancyOptions options)
    {
        options.DatabasePrefix = Read(values, "TENANCY_DB_PREFIX") ?? options.DatabasePrefix;
        options.DatabaseMaxPoolSize = ReadInt(values, "TENANCY_DB_MAX_POOL_SIZE") ?? options.DatabaseMaxPoolSize;
        options.DatabaseIdleTimeout = ReadSeconds(values, "TENANCY_DB_IDLE_SECONDS") ?? options.DatabaseIdleTimeout;
        options.DatabaseHost = Read(values, "TENANCY_DB_HOST") ?? options.DatabaseHost;
        options.DatabasePort = ReadInt(values, "TENANCY_DB_PORT") ?? options.DatabasePort;
        options.DatabaseUsername = Read(values, "TENANCY_DB_USERNAME") ?? options.DatabaseUsername;
        if (Read(values, "TENANCY_DB_PASSWORD") is { } dbPass)
            options.DatabasePassword = new Secret(dbPass);
        if (Read(values, "TENANCY_SQLITE_DIR") is not null)
            throw SettingsError.Of("TENANCY_SQLITE_DIR", "is now DB_SQLITE_DIR.");
    }

    private static void LoadHttp(IReadOnlyDictionary<string, string> values, TenancyOptions options)
    {
        options.Header = Read(values, "TENANCY_HEADER") ?? options.Header;
        options.CacheLifetime = ReadSeconds(values, "TENANCY_CACHE_SECONDS") ?? options.CacheLifetime;
        options.MaxCacheEntries = ReadInt(values, "TENANCY_CACHE_MAX_ENTRIES") ?? options.MaxCacheEntries;
    }

    private static void LoadHosts(IReadOnlyDictionary<string, string> values, TenancyOptions options)
    {
        options.CentralHosts = ReadList(values, "TENANCY_CENTRAL_HOSTS") ?? options.CentralHosts;
        options.SharedHosts = ReadList(values, "TENANCY_SHARED_HOSTS") ?? options.SharedHosts;
    }

    private static string? Read(IReadOnlyDictionary<string, string> values, string name) =>
        values.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    private static string[]? ReadList(IReadOnlyDictionary<string, string> values, string name) =>
        Read(values, name)?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static TimeSpan? ReadSeconds(IReadOnlyDictionary<string, string> values, string name) =>
        ReadInt(values, name) is { } seconds ? TimeSpan.FromSeconds(seconds) : null;

    private static int? ReadInt(IReadOnlyDictionary<string, string> values, string name)
    {
        if (Read(values, name) is not { } raw)
            return null;
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : throw new InvalidDataException(name);
    }
}
