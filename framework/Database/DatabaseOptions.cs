using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Database;

/// <summary>Driver-independent settings of the database subsystem.</summary>
public sealed record DatabaseOptions(string? Driver = null) : ISettings<DatabaseOptions>
{
    private readonly string? driver = NormalizeDriver(Driver);

    /// <inheritdoc />
    public static string Section => "database";

    /// <summary>Gets the configured database driver name, or null when unset.</summary>
    public string? Driver
    {
        get => driver;
        init => driver = NormalizeDriver(value);
    }

    /// <summary>Gets a value indicating whether migrations require history triggers when supported.</summary>
    public bool RequireHistoryTriggers { get; init; } = true;

    /// <summary>Gets an explicit base path for relative database paths, or null to use the application root.</summary>
    public string? BasePath { get; init; }

    /// <inheritdoc />
    public static DatabaseOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new(env.OptionalString("DB_CONNECTION"))
        {
            RequireHistoryTriggers = env.Bool("DB_REQUIRE_HISTORY_TRIGGERS", defaultValue: true),
        };
    }

    /// <summary>Returns the configured driver name, or the default driver registered by an installed driver package.</summary>
    public string? ResolveDriverName(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return string.IsNullOrWhiteSpace(Driver)
            ? services.GetService<DefaultDatabaseDriver>()?.Name
            : Driver;
    }

    /// <summary>Tells whether the selected driver has enough settings to open the central database.</summary>
    public bool IsConfigured(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var driverName = ResolveDriverName(services);
        if (string.IsNullOrWhiteSpace(driverName))
            return false;
        var resolved = services.GetKeyedService<IDatabaseDriver>(driverName);
        if (resolved is null)
            return !string.IsNullOrWhiteSpace(Driver);
        return resolved.IsConfigured(services);
    }

    /// <summary>Tells whether the current environment or an installed package requires a configured central database.</summary>
    public static bool IsRequired(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var app = services.GetService<AppOptions>() ?? services.GetService<ApplicationOptions>()?.App;
        return string.Equals(app?.Environment, "production", StringComparison.Ordinal)
            || services.GetServices<DatabaseRequirement>().Any(requirement => requirement.IsRequired(services));
    }

    /// <summary>Verifies that the selected driver is installed and configured when required.</summary>
    public void Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.GetService<ApplicationOptions>() is { SampleSettings: { } sample } app)
            CheckSample(services, app, sample);

        var required = IsRequired(services);
        var driverName = ResolveDriverName(services);
        if (string.IsNullOrWhiteSpace(driverName))
        {
            if (required)
                throw SettingsError.Missing("DB_CONNECTION");
            return;
        }

        if (!string.IsNullOrWhiteSpace(Driver) || required)
            services.CheckDriver<IDatabaseDriver>("DB_CONNECTION", driverName);

        var resolved = services.GetKeyedService<IDatabaseDriver>(driverName);
        if (resolved is null || !required)
            return;

        _ = resolved.ReadCentralSettings(services, "default", ResolveRoot(services));
    }

    private void CheckSample(IServiceProvider services, ApplicationOptions app, SettingsStore sample)
    {
        var envDriver = NormalizeDriver(app.Settings.CreateEnv().OptionalString("DB_CONNECTION"));
        var sampleDriver = NormalizeDriver(sample.CreateEnv().OptionalString("DB_CONNECTION"));
        var driverName = (Driver != envDriver ? Driver : sampleDriver) ?? services.GetService<DefaultDatabaseDriver>()?.Name;
        if (driverName is not null
            && services.GetKeyedService<IDatabaseDriver>(driverName) is { } sampleDriverImpl
            && sampleDriverImpl.IsConfigured(sample))
        {
            throw new InvalidDataException("APP_ENV");
        }
    }

    internal string ResolveRoot(IServiceProvider services) =>
        BasePath
        ?? services.GetService<IHostEnvironment>()?.ContentRootPath
        ?? services.GetService<SettingsStore>()?.BasePath
        ?? Directory.GetCurrentDirectory();

    internal static string? NormalizeDriver(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var trimmed = value.Trim();
        return string.Create(trimmed.Length, trimmed, static (span, text) =>
        {
            for (var i = 0; i < span.Length; i++)
                span[i] = char.ToLowerInvariant(text[i]);
        });
    }

    internal static string NormalizeDriverName(string value) => NormalizeDriver(value) ?? "";
}
