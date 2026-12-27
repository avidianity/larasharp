using System.Data.Common;

namespace Larasharp.Framework.Database.Contracts;

internal static class MigrationFailure
{
    internal const string FailedMigrationKey = "larasharp.migration";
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
        _ when driverReason is not null => driverReason,
        // The server refused, and the driver keeps the reason back because it can name the server or the login. The log has it.
        DbException { SqlState: not null } => null,
        DbException db when db.Data[FailedMigrationKey] is string file => $"Migration '{file}' failed.",
        _ when IsSafe(error) => error.Message,
        _ => null,
    };
}
