using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Framework.Foundation;
using Npgsql;
using System.Data.Common;
using System.Reflection;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Database;

internal abstract class DatabaseCommand(string root, string signature) : RuntimeCommand(signature)
{
    private static readonly string[] BoolFlags = ["pretend", "force", "no-history-check", "seed"];
    private static readonly string[] ValueFlags = ["step", "class"];

    public sealed override async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var options = Definition.LoadConfiguration(root);
        var migrationOptions = MigrationOptions.Default with
        {
            RequireHistoryTriggers = options.Database.RequireHistoryTriggers,
        };
        if (!options.DatabaseConfigured)
            throw new InvalidDataException(string.Equals(options.Database.Driver, "sqlite", StringComparison.Ordinal) ? "DB_DATABASE" : "DB_PASSWORD");
        var driver = ResolveDriver(options.Database.Driver);
        var connectionOptions = DatabaseConnectionOptions.FromOptions(options.Database, "migration") with
        {
            BasePath = options.Database.BasePath ?? root,
        };
        var seeders = DiscoverSeeders(Definition.ApplicationAssembly);
        var knownDatabasePath = driver is SqliteDatabaseDriver
            ? SqliteDatabaseDriver.ResolveKnownFilePath(connectionOptions)
            : null;
        string result;
        try
        {
            result = await MigrationCommand.RunAsync(
                BuildArgs(arguments),
                connectionOptions,
                driver,
                options.App.Environment,
                Path.Combine(root, "database"),
                migrationOptions,
                seeders,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (Describe(error, knownDatabasePath) is { } reason)
        {
            throw new RuntimeCommandException(reason, error);
        }
        await output.WriteLineAsync(result.AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Explains migration and SQL failures; returns null for connection, infrastructure, and unmarked failures.</summary>
    internal static string? Describe(Exception error, string? knownDatabasePath = null) => error switch
    {
        PostgresException sql => DescribePostgres(sql),
        _ when SqliteDatabaseDriver.DescribeError(error, knownDatabasePath) is { } sqliteReason => sqliteReason,
        DbException db when db.Data[MigrationRunner.FailedMigrationKey] is string file =>
            $"Migration '{file}' failed.",
        _ when MigrationFailure.IsSafe(error) => error.Message,
        _ => null,
    };

    internal static bool IsRegisteredDriver(string driver) =>
        driver is "pgsql" or "sqlite";

    private static IDatabaseDriver ResolveDriver(string driver) => SqlFileCatalog.NormalizeDriver(driver, nameof(driver)) switch
    {
        "pgsql" => new PostgresDatabaseDriver(),
        "sqlite" => new SqliteDatabaseDriver(),
        _ => throw new InvalidOperationException($"Database driver '{driver}' is not supported by database commands."),
    };

    private static string? DescribePostgres(PostgresException sql)
    {
        if (IsUnsafeSqlState(sql.SqlState))
            return null;
        var prefix = sql.Data[MigrationRunner.FailedMigrationKey] is string file
            ? $"Migration '{file}' failed: {sql.SqlState}"
            : $"Database command failed: {sql.SqlState}";
        return sql.SqlState == PostgresErrorCodes.InsufficientPrivilege
            ? prefix
            : $"{prefix}: {sql.MessageText}";
    }

    private static bool IsUnsafeSqlState(string? sqlState) =>
        string.IsNullOrEmpty(sqlState)
        || sqlState == PostgresErrorCodes.ObjectNotInPrerequisiteState
        || (sqlState.Length >= 2 && sqlState[..2] is "08" or "28" or "3D" or "53" or "57");

    internal string[] BuildArgs(Arguments arguments)
    {
        var args = new List<string> { Signature.Split(' ', 2)[0] };
        foreach (var flag in BoolFlags)
        {
            if (arguments.Has(flag))
                args.Add("--" + flag);
        }
        foreach (var flag in ValueFlags)
        {
            if (arguments.Get(flag) is { } value)
                args.Add($"--{flag}={value}");
        }
        return [.. args];
    }

    private static Dictionary<string, ISeeder> DiscoverSeeders(Assembly assembly) =>
        Discovery.Create<ISeeder>(assembly)
            .ToDictionary(seeder => seeder.GetType().Name, StringComparer.Ordinal);
}
