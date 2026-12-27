using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;

namespace Larasharp.Tests.Unit.Database;

/// <summary>Explains an error in the same way as a database command, for PostgreSQL and for SQLite.</summary>
internal static class DatabaseFailureText
{
    internal static string? Describe(Exception error) =>
        MigrationFailure.Describe(error, new SqliteDatabaseDriver().DescribeFailure(error) ?? new PostgresDatabaseDriver().DescribeFailure(error));
}
