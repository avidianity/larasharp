using Larasharp.Framework.Foundation;
using Larasharp.Framework.Tenancy.Cells;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells;

/// <summary>A process knows its role from the command that started it.</summary>
public sealed class CellProcessTests
{
    [Theory]
    [InlineData(null, true, "serve", true)]
    [InlineData("queue:work", false, "queue", true)]
    [InlineData("schedule:work", false, "schedule", true)]
    [InlineData("schedule:run", false, "command", false)]
    [InlineData("tenant:migrate", false, "command", false)]
    [InlineData(null, false, "command", false)]
    public void RoleFollowsTheCommand(string? command, bool isServer, string role, bool isLongRunning)
    {
        var process = CellProcess.Of("cell-a", command is null ? null : new RunningCommand(command), isServer);

        Assert.Equal((role, isLongRunning, true, false), (process.Role, process.IsLongRunning, process.HasCell, process.IsUnattached));
    }

    [Theory]
    [InlineData("cell:install", true)]
    [InlineData("cell:describe", true)]
    [InlineData("cell:migrate", true)]
    [InlineData("cell:prepare {move}", false)]
    [InlineData("migrate", false)]
    public void CommandsThatNeedNoTenantDoNotJoinTheCell(string signature, bool isUnattached) =>
        Assert.Equal(isUnattached, CellProcess.Of("", RunningCommand.Of(signature), isServer: false).IsUnattached);
}
