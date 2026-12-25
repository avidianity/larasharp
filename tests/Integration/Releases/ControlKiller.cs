using Larasharp.Tests.Integration.Tenancy.Cells;
using Larasharp.Tests.Integration.Tenancy.Cells.Control;

namespace Larasharp.Tests.Integration.Releases;

internal static class ControlKiller
{
    /// <summary>Kills a real control process just before a step.</summary>
    internal static async Task KillAsync(this ControlledCell cell, string step, params string[] command)
    {
        var hold = await cell.HoldAsync(step).ConfigureAwait(false);
        await using var holdLifetime = hold.ConfigureAwait(false);
        var process = ReleaseProcess.StartControl(cell.App.Workspace, command);
        await using var lifetime = process.ConfigureAwait(false);
        await process.WaitUntilAsync(cell.IsHeldAsync).ConfigureAwait(false);
        await process.KillAsync().ConfigureAwait(false);
        // The server sees the end of a waiting client late, so the test ends its session.
        await cell.Control.CutAsync().ConfigureAwait(false);
        await CellApp.WaitAsync(async () => !await cell.IsHeldAsync().ConfigureAwait(false)).ConfigureAwait(false);
    }
}
