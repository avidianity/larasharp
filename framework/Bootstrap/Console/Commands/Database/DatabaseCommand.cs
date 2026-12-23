using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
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
        var connectionString = DatabaseServiceProvider.ConnectionString(options);
        var seeders = DiscoverSeeders(Definition.ApplicationAssembly);
        string result;
        try
        {
            result = await MigrationCommand.RunAsync(
                BuildArgs(arguments),
                connectionString,
                options.App.Environment,
                Path.Combine(root, "database"),
                migrationOptions,
                seeders,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (Describe(error) is { } reason)
        {
            throw new RuntimeCommandException(reason, error);
        }
        await output.WriteLineAsync(result.AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Explains migration and SQL failures; returns null for connection, infrastructure, and unmarked failures.</summary>
    internal static string? Describe(Exception error) => error switch
    {
        PostgresException sql => DescribePostgres(sql),
        DbException db when db.Data[MigrationRunner.FailedMigrationKey] is string file =>
            $"Migration '{file}' failed.",
        _ when MigrationFailure.IsSafe(error) => error.Message,
        _ => null,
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
