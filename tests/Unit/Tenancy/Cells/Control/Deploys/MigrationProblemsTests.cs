using Larasharp.Framework.Tenancy.Deploys;
using Larasharp.Framework.Tenancy.Migrations;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Deploys;

public sealed class MigrationProblemsTests
{
    [Fact]
    public void TheSameProblemOfManyDatabasesIsOneLine()
    {
        var problems = new MigrationProblems();
        foreach (var tenant in (string[])["aa", "bb", "cc", "dd", "ee"])
            problems.Add(tenant, new MigrationProblem("m.sql", "It drops a table.", "Wait."));
        problems.Add("aa", new MigrationProblem("n.sql", "It drops a table.", "Wait."));
        problems.AddIncomplete("bb", "No answer.");

        Assert.Equal(
            [
                "Migration 'm.sql' must not run in aa, bb, cc and 2 more: It drops a table. Wait.",
                "Migration 'n.sql' must not run in aa: It drops a table. Wait.",
                "The check of the migrations is not complete for bb: No answer.",
            ],
            problems.All);
    }
}
