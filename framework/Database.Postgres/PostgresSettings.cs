using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Database;

/// <summary>Reads the settings of the PostgreSQL driver.</summary>
internal static class PostgresSettings
{
    private const int DefaultPort = 5432;
    private const string ExamplePassword = "change-me";

    internal static PostgresConnectionOptions Read(Env env, string connection)
    {
        ArgumentNullException.ThrowIfNull(env);
        ArgumentException.ThrowIfNullOrWhiteSpace(connection);
        var password = env.OptionalSecret("DB_PASSWORD") ?? throw SettingsError.Missing("DB_PASSWORD");
        if (password.Reveal() == ExamplePassword)
            throw SettingsError.Of("DB_PASSWORD", "still has the value of the example file.");
        return new PostgresConnectionOptions(
            connection,
            Required(env, "DB_HOST"),
            Number(env, "DB_PORT", 1, 65535) ?? DefaultPort,
            Required(env, "DB_DATABASE"),
            Required(env, "DB_USERNAME"),
            password)
        {
            ReadHosts = env.List("DB_READ_HOSTS"),
            Sticky = env.Bool("DB_STICKY", true),
            SslMode = env.OptionalString("DB_SSLMODE"),
            CommandTimeoutSeconds = Number(env, "DB_TIMEOUT", 0, 3600),
            MaxPoolSize = Number(env, "DB_MAX_POOL_SIZE", 1, 10000),
        };
    }

    private static string Required(Env env, string key) => env.OptionalString(key) ?? throw SettingsError.Missing(key);

    private static int? Number(Env env, string key, int minimum, int maximum) => env.OptionalInt(key) switch
    {
        null => null,
        { } value when value >= minimum && value <= maximum => value,
        _ => throw SettingsError.Of(key, $"must be a number from {minimum} to {maximum}."),
    };
}
