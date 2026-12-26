using Larasharp.Framework.Database.Migrations;
using Xunit;
using static Larasharp.Tests.Integration.Tenancy.Cells.Control.MigrationSteps;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control;

public sealed class FrameworkMigrationTests
{
    /// <summary>The manual says that a new database needs the command 'migrate' first.</summary>
    [DatabaseFact]
    public Task TheCheckRefusesThePendingMigrationsOfTheFramework() => RunAsync(async (folder, database) =>
    {
        var files = Directory.GetFiles(Path.Combine(folder, "migrations", "pgsql")).Order(StringComparer.Ordinal).Select(MigrationFile.Load).ToArray();
        var problems = FindProblems(files, [], await ReadFactsAsync(database).ConfigureAwait(true));

        Assert.Equal(files.Select(static file => file.Name), problems.Select(static problem => problem.Migration).Distinct(StringComparer.Ordinal));
    });
}
