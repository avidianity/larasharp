using Larasharp.Framework.Database.Migrations;
using Npgsql;
using System.Data.Common;

namespace Larasharp.Framework.Database.Contracts;

internal static class MigrationFailure
{
    internal const string SafeMessageKey = "larasharp.migration.safe";

    internal static T MarkSafe<T>(T exception) where T : Exception
    {
        exception.Data[SafeMessageKey] = true;
        return exception;
    }

    internal static bool IsSafe(Exception exception) =>
        exception.Data[SafeMessageKey] is true;

    /// <summary>Explains a failure without connection details, or returns null when no safe explanation exists.</summary>
    /// <param name="error">The failure of a migration, a seeder, or a query.</param>
    /// <param name="driverReason">The explanation of the driver, for errors that only the driver knows.</param>
    internal static string? Describe(Exception error, string? driverReason) => error switch
    {
        PostgresException sql => DescribePostgres(sql),
        _ when driverReason is not null => driverReason,
        DbException db when db.Data[MigrationRunner.FailedMigrationKey] is string file => $"Migration '{file}' failed.",
        _ when IsSafe(error) => error.Message,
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
}
