using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database.Contracts;
using System.Globalization;

namespace Larasharp.Framework.Database;

/// <summary>
/// Lets the selected driver read its settings. Code can change <see cref="ApplicationOptions.Database"/>, so its values win over the environment.
/// A driver of a third party can have settings that the framework does not know. It gets the environment, with the values of code on top.
/// </summary>
internal static class DatabaseSettings
{
    internal static DatabaseConnectionOptions Read(ApplicationOptions options, IDatabaseDriver driver, string connection, string root)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(driver);
        var basePath = string.IsNullOrWhiteSpace(options.Database.BasePath) ? root : options.Database.BasePath;
        // Without a configured database, ReadSettings names the setting to change, so that no command reaches a server with the example password.
        if (options.DatabaseConfigured && driver.FromOptions(options.Database with { BasePath = basePath }, connection) is { } settings)
            return settings;
        var values = new Dictionary<string, string>(options.Raw, StringComparer.Ordinal);
        foreach (var (key, value) in ValuesOf(options.Database))
            values[key] = value ?? "";
        return driver.ReadSettings(new Env(values), connection, basePath);
    }

    private static IEnumerable<(string Key, string? Value)> ValuesOf(DatabaseOptions database) =>
    [
        ("DB_HOST", database.Host),
        ("DB_PORT", database.Port == 0 ? null : Text(database.Port)),
        ("DB_DATABASE", database.Database),
        ("DB_USERNAME", database.Username),
        ("DB_PASSWORD", database.Password.Reveal()),
        ("DB_READ_HOSTS", string.Join(",", database.ReadHosts)),
        ("DB_STICKY", database.Sticky ? bool.TrueString : bool.FalseString),
        ("DB_SSLMODE", database.SslMode),
        ("DB_TIMEOUT", Text(database.CommandTimeoutSeconds)),
        ("DB_MAX_POOL_SIZE", Text(database.MaxPoolSize)),
        ("DB_FOREIGN_KEYS", database.ForeignKeys ? bool.TrueString : bool.FalseString),
        ("DB_BUSY_TIMEOUT", Text(database.BusyTimeoutMilliseconds)),
        ("DB_JOURNAL_MODE", database.JournalMode),
        ("DB_SYNCHRONOUS", database.Synchronous),
        ("DB_SQLITE_DIR", database.DatabaseDirectory),
    ];

    private static string? Text(int? value) => value?.ToString(CultureInfo.InvariantCulture);
}
