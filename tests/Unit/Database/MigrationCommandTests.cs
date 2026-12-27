using Larasharp.Framework.Database;
using Larasharp.Tests.Support.Database;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class MigrationCommandTests
{
    [Theory]
    [InlineData("unknown")]
    [InlineData("make:migration")]
    public Task RejectsUnknownOrIncompleteCommandsBeforeConnecting(string command) =>
        Assert.ThrowsAsync<ArgumentException>("args", () =>
            PostgresMigrations.RunAsync([command], "", "testing", cancellationToken: TestContext.Current.CancellationToken));

    [Fact]
    public Task RejectsExtraArgumentsBeforeConnecting() =>
        Assert.ThrowsAsync<ArgumentException>("args", () =>
            PostgresMigrations.RunAsync(["migrate", "extra"], "", "testing", cancellationToken: TestContext.Current.CancellationToken));

    [Fact]
    public Task RejectsPathSeparatorsInMigrationNames() =>
        Assert.ThrowsAsync<ArgumentException>("name", () =>
            PostgresMigrations.RunAsync(["make:migration", "create_users/extra"], "", "local", cancellationToken: TestContext.Current.CancellationToken));

    [Fact]
    public async Task SqlSessionFallsBackToEmbeddedQueriesAndHonorsDiskOverrides()
    {
        var temp = Directory.CreateTempSubdirectory("larasharp-sql-");
        try
        {
            Assert.NotEmpty(SqlSession.ReadQuery(temp.FullName, "pgsql", "lock"));
            Assert.Throws<FileNotFoundException>(() => SqlSession.ReadQuery(temp.FullName, "pgsql", "does_not_exist"));
            Assert.Throws<ArgumentException>("name", () => SqlSession.ReadQuery(temp.FullName, "pgsql", "../lock"));

            var driverDir = temp.CreateSubdirectory("pgsql");
            await File.WriteAllTextAsync(
                Path.Combine(driverDir.FullName, "lock.sql"),
                "select 42;",
                TestContext.Current.CancellationToken);
            Assert.Equal("select 42;", SqlSession.ReadQuery(temp.FullName, "pgsql", "lock"));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }
}
