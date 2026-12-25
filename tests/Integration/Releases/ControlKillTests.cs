using Larasharp.Framework.Console;
using Larasharp.Tests.Integration.Tenancy.Cells;
using Larasharp.Tests.Integration.Tenancy.Cells.Control;
using Larasharp.Tests.Integration.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Releases;

/// <summary>Kills a real control process while a tenant is closed.</summary>
[Trait("Category", "Integration")]
public sealed class ControlKillTests
{
    [DatabaseTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AKilledProcessKeepsTheBlockUntilTheOperatorGoesOn(bool isUndo) => CellApp.RunAsync(async app =>
    {
        const string Rows = "select input->>'cell', status from framework.operations order by id";
        var root = app.Workspace.Root;
        var closed = Path.Combine(root, "closed");
        await File.WriteAllTextAsync(Path.Combine(root, "hold"), "", CellApp.Token).ConfigureAwait(false);
        await KillAsync("closed", "test:drain", "old").ConfigureAwait(false);
        var id = await File.ReadAllTextAsync(closed, CellApp.Token).ConfigureAwait(false);
        if (isUndo)
            await KillAsync("undoing", "operation:cancel", id).ConfigureAwait(false);
        File.Delete(Path.Combine(root, "hold"));
        Assert.Equal(["old running"], await app.ExecuteAsync(Rows).ConfigureAwait(false));
        var command = isUndo ? "operation:cancel" : "operation:retry";
        var control = new ControlApp(app, ControlRunner.CreatePart(root));

        var (code, output) = await control.RunAsync("test:drain", "new").ConfigureAwait(false);

        Assert.Equal(CommandExitCodes.Failure, code);
        Assert.Contains($"'{command} {id}'", output, StringComparison.Ordinal);
        Assert.Equal(id, await File.ReadAllTextAsync(closed, CellApp.Token).ConfigureAwait(false));

        Assert.Equal(CommandExitCodes.Success, (await control.RunAsync(command, id).ConfigureAwait(false)).Code);
        Assert.False(File.Exists(closed));
        Assert.Equal([isUndo ? "old cancelled" : "old done", "new failed"], await app.ExecuteAsync(Rows).ConfigureAwait(false));

        async Task KillAsync(string entry, params string[] arguments)
        {
            var process = ReleaseProcess.StartControl(app.Workspace, arguments);
            await using var lifetime = process.ConfigureAwait(false);
            await process.WaitForAsync(entry).ConfigureAwait(false);
            await process.KillAsync().ConfigureAwait(false);
        }
    });
}
