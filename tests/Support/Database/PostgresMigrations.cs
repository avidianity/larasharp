using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Support;

namespace Larasharp.Tests.Support.Database;

/// <summary>Runs a migration command on a PostgreSQL database that the test knows by its connection string.</summary>
internal static class PostgresMigrations
{
    internal static Task<string> RunAsync(
        string[] args, string connectionString, string? environment, string? directory, CancellationToken cancellationToken) =>
        RunAsync(args, connectionString, environment, directory, options: null, seeders: null, cancellationToken);

    /// <summary>Accepts an empty connection string, because many mistakes in the arguments must show before the command connects.</summary>
    internal static Task<string> RunAsync(
        string[] args,
        string connectionString,
        string? environment,
        string? directory = null,
        MigrationOptions? options = null,
        IReadOnlyDictionary<string, ISeeder>? seeders = null,
        CancellationToken cancellationToken = default) =>
        MigrationCommand.RunAsync(
            args,
            new PostgresConnectionOptions("migration", "", 0, "", "", new Secret("")) { ConnectionString = connectionString },
            new PostgresDatabaseDriver(),
            environment,
            directory,
            options,
            seeders,
            cancellationToken);
}
