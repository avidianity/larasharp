using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Database;

/// <summary>The settings of the PostgreSQL database driver.</summary>
public sealed record PostgresSettings : ISettings<PostgresSettings>
{
    private const string ExamplePassword = "change-me";

    /// <inheritdoc />
    public static string Section => "database.pgsql";

    public string Host { get; init; } = "";
    public int? Port { get; init; }
    public string Database { get; init; } = "";
    public string Username { get; init; } = "";
    public Secret Password { get; init; } = new("");
    public IReadOnlyList<string> ReadHosts { get; init; } = [];
    public bool Sticky { get; init; } = true;
    public string? SslMode { get; init; }
    public int? CommandTimeoutSeconds { get; init; }
    public int? MaxPoolSize { get; init; }

    /// <summary>Gets a value indicating whether a non-example password is set.</summary>
    public bool IsConfigured => IsConfiguredPassword(Password.Reveal());

    internal static bool IsConfiguredPassword(string? password) => password is not (null or "" or ExamplePassword);

    /// <inheritdoc />
    public static PostgresSettings Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new()
        {
            Host = env.String("DB_HOST", ""),
            Port = env.OptionalInt("DB_PORT"),
            Database = env.String("DB_DATABASE", ""),
            Username = env.String("DB_USERNAME", ""),
            Password = env.Secret("DB_PASSWORD"),
            ReadHosts = env.List("DB_READ_HOSTS"),
            Sticky = env.Bool("DB_STICKY", defaultValue: true),
            SslMode = env.OptionalString("DB_SSLMODE"),
            CommandTimeoutSeconds = env.OptionalInt("DB_TIMEOUT"),
            MaxPoolSize = env.OptionalInt("DB_MAX_POOL_SIZE"),
        };
    }

    /// <summary>Checks ranges and required PostgreSQL settings when this driver is selected.</summary>
    public void Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var database = services.GetService<DatabaseOptions>();
        var selected = database?.ResolveDriverName(services);
        if (selected != PostgresConnectionOptions.DriverName)
            return;

        CheckRanges();
        if (IsConfigured || DatabaseOptions.IsRequired(services))
            CheckRequired();
    }

    /// <summary>Creates connection options after checking required values and ranges.</summary>
    public PostgresConnectionOptions ToConnectionOptions(string connection = "default")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connection);
        CheckRequired();
        CheckRanges();
        return new PostgresConnectionOptions(connection, Host, Port!.Value, Database, Username, Password)
        {
            ReadHosts = ReadHosts,
            Sticky = Sticky,
            SslMode = SslMode,
            CommandTimeoutSeconds = CommandTimeoutSeconds,
            MaxPoolSize = MaxPoolSize,
        };
    }

    internal static PostgresConnectionOptions Read(Env env, string connection) =>
        Read(env).ToConnectionOptions(connection);

    private void CheckRequired()
    {
        if (Password.IsEmpty)
            throw SettingsError.Missing("DB_PASSWORD");
        if (Password.Reveal() == ExamplePassword)
            throw SettingsError.Example("DB_PASSWORD");
        if (string.IsNullOrWhiteSpace(Host))
            throw SettingsError.Missing("DB_HOST");
        if (Port is null)
            throw SettingsError.Missing("DB_PORT");
        if (string.IsNullOrWhiteSpace(Database))
            throw SettingsError.Missing("DB_DATABASE");
        if (string.IsNullOrWhiteSpace(Username))
            throw SettingsError.Missing("DB_USERNAME");
    }

    private void CheckRanges()
    {
        if (Port is < 1 or > 65535)
            throw SettingsError.Of("DB_PORT", "must be a number from 1 to 65535.");
        if (CommandTimeoutSeconds is < 1 or > 3600)
            throw SettingsError.Of("DB_TIMEOUT", "must be a number from 1 to 3600.");
        if (MaxPoolSize is < 1 or > 10000)
            throw SettingsError.Of("DB_MAX_POOL_SIZE", "must be a number from 1 to 10000.");
        if (!string.IsNullOrWhiteSpace(SslMode) && !PostgresConnectionString.TryParseSslMode(SslMode, out _))
            throw SettingsError.Of("DB_SSLMODE", $"must be one of: {PostgresConnectionString.SupportedSslModes}.");
    }
}
