using Larasharp.Framework.Configuration;
using Npgsql;

namespace Larasharp.Framework.Database;

/// <summary>Turns the settings of a connection into a connection string for Npgsql.</summary>
internal static class PostgresConnectionString
{
    internal static string SupportedSslModes { get; } = string.Join(", ", Enum.GetNames<SslMode>());
    internal static string Build(PostgresConnectionOptions options, bool readOnly)
    {
        if (readOnly && !string.IsNullOrWhiteSpace(options.ReadConnectionString))
            return options.ReadConnectionString;
        if (!string.IsNullOrWhiteSpace(options.ConnectionString))
            return options.ConnectionString;
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = readOnly && options.ReadHosts.Count > 0 ? string.Join(",", options.ReadHosts) : options.Host,
            Port = options.Port,
            Database = options.Database,
            Username = options.Username,
            Password = options.Password.Reveal(),
        };
        if (!string.IsNullOrWhiteSpace(options.SslMode))
            builder.SslMode = ReadSslMode(options.SslMode);
        AddOptional(builder, options);
        return builder.ConnectionString;
    }

    internal static bool TryParseSslMode(string? value, out SslMode mode)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            mode = default;
            return false;
        }
        return Enum.TryParse(value, ignoreCase: true, out mode)
            && value.Equals(Enum.GetName(mode), StringComparison.OrdinalIgnoreCase);
    }

    private static SslMode ReadSslMode(string value) =>
        TryParseSslMode(value, out var mode)
            ? mode
            : throw SettingsError.Of("DB_SSLMODE", $"must be one of: {SupportedSslModes}.");

    private static void AddOptional(NpgsqlConnectionStringBuilder builder, PostgresConnectionOptions options)
    {
        if (options.CommandTimeoutSeconds is { } timeout)
            builder.CommandTimeout = timeout;
        if (options.MaxPoolSize is { } poolSize)
            builder.MaxPoolSize = poolSize;
        if (options.SearchPath is { } searchPath)
            builder.SearchPath = searchPath;
        if (options.ApplicationName is { } applicationName)
            builder.ApplicationName = applicationName;
    }
}
