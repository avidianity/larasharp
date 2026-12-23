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
}
