using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Cells;

/// <summary>Uses the commands for cells, tenants and servers together, with a control login that is no superuser.</summary>
[Trait("Category", "Integration")]
public sealed class CellTenantTests
{
    [DatabaseTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ANewCellNeedsNoMoreRightsForItsTenants(bool isOtherServer) => CellTool.RunWithControlLoginAsync(["cell-a"], async (tool, _) =>
    {
        await tool.StartProcessesAsync().ConfigureAwait(false);
        await tool.SucceedAsync(tool.CreateArguments("cell-a", isOtherServer ? [$"--server={tool.OtherServer}"] : [])).ConfigureAwait(false);
        await tool.SucceedAsync("server:check").ConfigureAwait(false);

        await tool.SucceedAsync("tenant:create", "acme", "--cell=cell-a").ConfigureAwait(false);

        // Only the cell can finish the tenant, and everything else is right.
        var output = await tool.FailAsync("server:check").ConfigureAwait(false);
        Assert.Contains("Tenant 'acme' is not finished. Run this command in cell 'cell-a': tenant:create acme", output, StringComparison.Ordinal);
        Assert.Contains("The check found 1 problems.", output, StringComparison.Ordinal);
    });
}
