using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control;

/// <summary>An action whose work comes from the test.</summary>
internal sealed class DrainAction(
    Func<string, OperationRun, CancellationToken, Task> work, Func<OperationRun, Task> undo)
    : OperationAction<DrainInput>("cell.drain", DrainJson.Default.DrainInput)
{
    protected override Task RunAsync(DrainInput input, OperationRun run, CancellationToken cancellationToken) => work(input.Cell, run, cancellationToken);

    protected override Task CancelAsync(DrainInput input, OperationRun run, CancellationToken cancellationToken) => undo(run);
}
