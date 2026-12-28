using System.Data.Common;

namespace Larasharp.Framework.Database.Contracts;

/// <summary>Identifies migration failures that commands can safely explain.</summary>
public static class MigrationFailure
{
    /// <summary>Names the exception data entry containing the failed migration.</summary>
    public const string FailedMigrationKey = "larasharp.migration";
    internal const string SafeMessageKey = "larasharp.migration.safe";

    /// <summary>Marks an exception whose message contains no secrets as safe to display.</summary>
    public static T MarkSafe<T>(T exception) where T : Exception
    {
        ArgumentNullException.ThrowIfNull(exception);
        exception.Data[SafeMessageKey] = true;
        return exception;
    }

    /// <summary>Checks whether a driver marked the message safe to display.</summary>
    public static bool IsSafe(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.Data[SafeMessageKey] is true;
    }

    /// <summary>Explains a failure without connection details, or returns null when no safe explanation exists.</summary>
    /// <param name="error">The failure of a migration, a seeder, or a query.</param>
    /// <param name="driverReason">The explanation of the driver, for errors that only the driver knows.</param>
    public static string? Describe(Exception error, string? driverReason) => error switch
    {
        _ when driverReason is not null => driverReason,
        // The server refused, and the driver keeps the reason back because it can name the server or the login. The log has it.
        DbException { SqlState: not null } => null,
        DbException db when db.Data[FailedMigrationKey] is string file => $"Migration '{file}' failed.",
        _ when IsSafe(error) => error.Message,
        _ => null,
    };
}
