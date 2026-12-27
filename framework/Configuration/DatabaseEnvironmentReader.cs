using Larasharp.Framework.Support;
using System.Globalization;

namespace Larasharp.Framework.Configuration;

internal static class DatabaseEnvironmentReader
{
    internal const string DefaultDriver = "pgsql";

    private static readonly string[] ValidJournalModes = ["DELETE", "TRUNCATE", "PERSIST", "MEMORY", "WAL", "OFF"];
    private static readonly string[] ValidSynchronousModes = ["OFF", "NORMAL", "FULL", "EXTRA"];

    internal static DatabaseOptions Read(EnvironmentValues values, string? basePath)
    {
        if (!values.Raw.Keys.Any(key => key.StartsWith("DB_", StringComparison.Ordinal)))
            return new("", 5432, "", "", new Secret("")) { BasePath = basePath };

        var driver = values.OptionalString("DB_CONNECTION") ?? DefaultDriver;
        // The driver of a third party demands its own settings itself.
        var isDefault = string.Equals(driver, DefaultDriver, StringComparison.OrdinalIgnoreCase);
        var isKnown = isDefault || string.Equals(driver, "sqlite", StringComparison.OrdinalIgnoreCase);
        var host = Text(isDefault, "DB_HOST");
        var port = isDefault ? values.Number("DB_PORT", 65535) : values.OptionalNumber("DB_PORT", 65535) ?? 0;
        var database = Text(isKnown, "DB_DATABASE");
        var username = Text(isDefault, "DB_USERNAME");
        var password = new Secret(values.OptionalString("DB_PASSWORD") ?? "");

        return new DatabaseOptions(host, port, database, username, password)
        {
            Driver = driver,
            ReadHosts = values.OptionalList("DB_READ_HOSTS"),
            Sticky = values.OptionalBool("DB_STICKY", fallback: true),
            SslMode = values.OptionalString("DB_SSLMODE"),
            CommandTimeoutSeconds = values.OptionalNumber("DB_TIMEOUT", 3600),
            MaxPoolSize = values.OptionalNumber("DB_MAX_POOL_SIZE", 10000),
            RequireHistoryTriggers = values.OptionalBool("DB_REQUIRE_HISTORY_TRIGGERS", fallback: true),
            ForeignKeys = values.OptionalBool("DB_FOREIGN_KEYS", fallback: true),
            BusyTimeoutMilliseconds = ReadOptionalNonNegative(values, "DB_BUSY_TIMEOUT", 3_600_000),
            JournalMode = ReadAllowedMode(values, "DB_JOURNAL_MODE", ValidJournalModes),
            Synchronous = ReadAllowedMode(values, "DB_SYNCHRONOUS", ValidSynchronousModes),
            DatabaseDirectory = values.OptionalString("DB_SQLITE_DIR"),
            BasePath = basePath,
        };

        string Text(bool isRequired, string key) => isRequired ? values.Get(key) : values.OptionalString(key) ?? "";
    }

    private static int? ReadOptionalNonNegative(EnvironmentValues values, string key, int maximum)
    {
        if (!values.Has(key))
            return null;
        return int.TryParse(values.Get(key), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            && number >= 0 && number <= maximum
            ? number
            : throw new InvalidDataException(key);
    }

    private static string? ReadAllowedMode(EnvironmentValues values, string key, string[] allowed)
    {
        var raw = values.OptionalString(key);
        if (raw is null)
            return null;
        var matched = allowed.FirstOrDefault(mode => string.Equals(mode, raw, StringComparison.OrdinalIgnoreCase));
        return matched ?? throw new InvalidDataException(key);
    }
}
