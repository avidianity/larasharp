using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Deploys;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Moves;
using Larasharp.Framework.Tenancy.Tenants;
using Larasharp.Tests.Integration.Tenancy.Cells.Control;

namespace Larasharp.Tests.Integration.Releases;

/// <summary>Is the entry point of a control tool with one action. A file stands for the closed tenant, and names the operation that closed it.</summary>
internal static class ControlRunner
{
    internal const string Argument = "--control";

    internal static Task<int> RunAsync(string[] args) => CellControl.RunAsync(
        args[1..], args[0], [new OperationsPart(), new DatabasesPart(), new TenantsPart(), new DeploysPart(), new MovesPart(), CreatePart(args[0])], System.Console.Out, System.Console.Error, CancellationToken.None);

    /// <summary>While the file <c>hold</c> exists, the action and its undo never end, so a test can kill the process there.</summary>
    internal static DrainPart CreatePart(string root)
    {
        var journal = new ReleaseJournal(root);
        var closed = Path.Combine(root, "closed");
        return new DrainPart(
            async (_, run, token) =>
            {
                await run.StepAsync("close", token).ConfigureAwait(false);
                await File.WriteAllTextAsync(closed, run.Id.ToString(), token).ConfigureAwait(false);
                await OpenAsync("closed").ConfigureAwait(false);
            },
            async run =>
            {
                await run.StepAsync("open", CancellationToken.None).ConfigureAwait(false);
                await OpenAsync("undoing").ConfigureAwait(false);
            });

        async Task OpenAsync(string entry)
        {
            journal.Add(entry);
            if (File.Exists(Path.Combine(root, "hold")))
                await Task.Delay(Timeout.Infinite).ConfigureAwait(false);
            File.Delete(closed);
        }
    }
}
