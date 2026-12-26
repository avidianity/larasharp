using Larasharp.Framework.Database;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Migrations;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Migrations;

public sealed class MigrationHistoryTests
{
    [Theory]
    [InlineData("", "")]
    [InlineData("1 2", "")]
    [InlineData("1 2", "1")]
    [InlineData("1 2", "1 2")]
    [InlineData("1", "1 2")]
    public void ADatabaseThatIsBehindOrAheadIsAccepted(string described, string applied) => Assert.Empty(Checked.History(described, applied));

    [Fact]
    public void AnAppliedMigrationIsNotCheckedAgain() => Assert.Equal("2", Assert.Single(Checked.History("1 2", "1", ["1.4", "1.5"])).Migration);

    [Theory]
    [InlineData("1:new 2", "1:old")]
    [InlineData("1:new", "1:old 2")]
    public void AChangedFileIsRefused(string described, string applied)
    {
        var problem = Assert.Single(Checked.History(described, applied));
        Assert.Equal("1", problem.Migration);
        Assert.Contains("changed after the database applied it", problem.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AMigrationThatOnlyTheDatabaseHasIsRefusedWhenTheVersionHasOthers()
    {
        var problem = Assert.Single(Checked.History("1 2", "1 3"));
        Assert.Equal("3", problem.Migration);
        Assert.Contains("move the tenants to a cell of that line", problem.WayOut, StringComparison.Ordinal);
    }

    [Fact]
    public void AMigrationBeforeAnAppliedOneIsRefused()
    {
        var problem = Assert.Single(Checked.History("1 2 3 4", "1 3"));
        Assert.Equal("2", problem.Migration);
        Assert.Contains("later migration '3'", problem.Reason, StringComparison.Ordinal);
        Assert.Contains("another database already applied", problem.WayOut, StringComparison.Ordinal);
    }

    [Fact]
    public void AllDifferencesAreReportedTogether() =>
        Assert.Equal(["9", "2", "3"], Checked.History("1 2 3:new", "1 9 3:old").Select(static problem => problem.Migration));

    [Fact]
    public void AnOlderLineGetsNoNewMigration()
    {
        var problems = Checked.History("1 2 3", "1", ["1.4", "1.9", "1.10"]);
        Assert.Equal(["2", "3"], problems.Select(static problem => problem.Migration));
        Assert.All(problems, static problem =>
        {
            Assert.Contains("a cell of the newer line 1.10 exists", problem.Reason, StringComparison.Ordinal);
            Assert.Equal("Move the tenants of this cell to a cell of the line 1.10. Then deploy the change there.", problem.WayOut);
        });
    }

    [Fact]
    public void AnOlderLineWithoutNewMigrationsAndTheNewestLineAreAccepted()
    {
        Assert.Empty(Checked.History("1 2", "1 2", ["1.5"]));
        Assert.Empty(Checked.History("1 2", "1", ["1.3"]));
        Assert.Empty(Checked.History("1 2", "1", []));
    }

    /// <summary>A wrong list would make tables count as new that the old version already uses.</summary>
    [Theory]
    [InlineData("1 2 3", "1", "1 x", "", "running version has the migration 'x'")]
    [InlineData("1 2 3", "1", "", "1 x", "database 'two' has the migration 'x'")]
    [InlineData("1 2 3", "", "x", "", "running version has the migration 'x'")]
    [InlineData("1 2 3", "1", "1 2 4", "", "running version has the migration '4'")]
    public void AForeignMigrationOfTheRunningVersionOrAnotherDatabaseStopsTheCheck(string described, string applied, string running, string other, string message)
    {
        var error = Assert.Throws<TenancyException>(() => Checked.History(described, applied, running: running, other: other));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
        Assert.Contains("same kind", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1 2", "1", "1 2 3", "")]
    [InlineData("1 2", "1", "", "1 2 3")]
    [InlineData("1 2", "1", "1", "1 2")]
    [InlineData("1 2", "1 2", "1 x", "1 x")]
    public void ALowerVersionMayReturnAndNothingPendingNeedsNoCheck(string described, string applied, string running, string other) =>
        Assert.Empty(Checked.History(described, applied, running: running, other: other));

    [Fact]
    public void TheDifferencesOfTheDatabaseItselfAreProblems() =>
        Assert.Equal(["3"], Checked.History("1 2", "1 3", running: "1 3").Select(static problem => problem.Migration));

    /// <summary>Another database that is ahead shows that a running process may use the table.</summary>
    [Fact]
    public void ATableOfADatabaseThatIsAheadIsNotNew()
    {
        DescribedMigration[] described = [new("1", "same", "create table items (id int)"), new("2", "same", "create index on items (id)")];
        AppliedMigration[] ahead = [new("1", "same", 1)];
        var databases = new Dictionary<string, IReadOnlyList<AppliedMigration>>(StringComparer.Ordinal) { ["one"] = [], ["two"] = ahead };
        Assert.Equal("2", Assert.Single(MigrationCheck.FindProblems("1.4", ["1.4"], described, RunningVersion.None, "one", databases, Checked.Facts)).Migration);
    }

    [Fact]
    public void ADatabaseWithoutItsMigrationsStopsTheCheck()
    {
        var databases = new Dictionary<string, IReadOnlyList<AppliedMigration>>(StringComparer.Ordinal) { ["two"] = [] };
        var error = Assert.Throws<TenancyException>(() => MigrationCheck.FindProblems("1.4", ["1.4"], [], RunningVersion.None, "one", databases, Checked.Facts));
        Assert.Contains("the database 'one'", error.Message, StringComparison.Ordinal);
    }

    /// <summary>A stored description of another control tool can miss the list, and then every table would count as new.</summary>
    [Fact]
    public void ARunningVersionWithoutMigrationsStopsTheCheck()
    {
        var stored = ApplicationDescription.ParseStored("one", """{"version": "1.4.0", "migrations": {}}""");
        DescribedMigration[] described = [new("1", "same", "create table items (id int)")];
        var error = Assert.Throws<TenancyException>(() => Checked.Find(described, new RunningVersion(stored.Migrations.Tenant), []));
        Assert.Contains("has no migrations for this kind of database", error.Message, StringComparison.Ordinal);
    }
}
